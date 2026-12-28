using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace AudioSwitch.Shell;

internal static partial class Native
{
    internal static void DisableWindowTransitions(nint hwnd)
    {
        // The flyout supplies its own slide; DWM must not animate a stale surface on show/hide.
        var disabled = 1;
        _ = DwmSetWindowAttribute(hwnd, 3, ref disabled, sizeof(int)); // DWMWA_TRANSITIONS_FORCEDISABLED
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint value);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(
        nint hwnd,
        nint region,
        [MarshalAs(UnmanagedType.Bool)] bool redraw
    );

    [LibraryImport(
        "user32.dll",
        EntryPoint = "FindWindowExW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    private static partial nint FindWindowEx(
        nint parent,
        nint after,
        string className,
        string? title
    );

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(in Rect rect, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    private static nint TaskbarAt(MonitorInfo monitor, out Rect bounds)
    {
        foreach (var className in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint handle = 0;
            while ((handle = FindWindowEx(0, handle, className, null)) != 0)
            {
                if (
                    GetWindowRect(handle, out bounds)
                    && bounds.Right > monitor.Monitor.Left
                    && bounds.Left < monitor.Monitor.Right
                    && bounds.Bottom > monitor.Monitor.Top
                    && bounds.Top < monitor.Monitor.Bottom
                )
                {
                    return handle;
                }
            }
        }

        bounds = default;
        return 0;
    }

    internal sealed class FlyoutAnimation : IDisposable
    {
        private readonly Window window;
        private readonly nint hwnd;
        private readonly Rect target;
        private readonly Rect screen;
        private readonly bool needsClip;
        private readonly bool topmost;
        private readonly nint taskbar;
        private readonly int offsetX;
        private readonly int offsetY;
        private readonly bool closing;
        private readonly Action? completed;
        private readonly Stopwatch clock = new();
        private readonly System.Windows.Threading.DispatcherTimer timer;
        private readonly KeySpline entrance = new(0, 0, 0, 1);
        private readonly KeySpline exit = new(1, 0, 1, 1);
        private bool finished;
        private bool prepared;

        internal FlyoutAnimation(
            Window window,
            Rect anchor,
            bool closing = false,
            Action? completed = null
        )
        {
            this.window = window;
            this.closing = closing;
            this.completed = completed;
            hwnd = new WindowInteropHelper(window).Handle;
            timer = new(System.Windows.Threading.DispatcherPriority.Render, window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            timer.Tick += Render;
            if (!GetWindowRect(hwnd, out target))
            {
                return;
            }

            var monitor = MonitorAt(new Point { X = anchor.Left, Y = anchor.Top });
            taskbar = TaskbarAt(monitor, out var bar);
            if (taskbar == 0)
            {
                return;
            }

            topmost = window.Topmost;
            screen = monitor.Monitor;
            if (bar.Right - bar.Left >= bar.Bottom - bar.Top)
            {
                if (
                    Math.Abs(bar.Top - monitor.Monitor.Top)
                    < Math.Abs(bar.Bottom - monitor.Monitor.Bottom)
                )
                {
                    offsetY = screen.Top - target.Bottom;
                }
                else
                {
                    offsetY = screen.Bottom - target.Top;
                }
            }
            else if (
                Math.Abs(bar.Left - monitor.Monitor.Left)
                < Math.Abs(bar.Right - monitor.Monitor.Right)
            )
            {
                offsetX = screen.Left - target.Right;
            }
            else
            {
                offsetX = screen.Right - target.Left;
            }

            // Let the display edge crop the slide unless it would spill onto another
            // monitor. The work area can reserve a full strip for a floating dock.
            var staged = new Rect
            {
                Left = target.Left + offsetX,
                Right = target.Right + offsetX,
                Top = target.Top + offsetY,
                Bottom = target.Bottom + offsetY,
            };
            needsClip = MonitorFromRect(in staged, 0) != 0; // MONITOR_DEFAULTTONULL
            prepared = Frame(closing ? 1 : 0);
            if (!prepared)
            {
                Restore();
            }
        }

        internal void Start()
        {
            if (finished || clock.IsRunning)
            {
                return;
            }

            if (!prepared || !SystemParameters.ClientAreaAnimation)
            {
                Complete();
                return;
            }

            clock.Start();
            timer.Start();
        }

        private void Render(object? sender, EventArgs e)
        {
            var progress = Math.Clamp(
                clock.Elapsed.TotalMilliseconds / (closing ? 167 : 250),
                0,
                1
            );
            if (!window.IsVisible || !SystemParameters.ClientAreaAnimation || progress >= 1)
            {
                Complete();
                return;
            }

            var visible = closing
                ? 1 - exit.GetSplineProgress(progress)
                : entrance.GetSplineProgress(progress);
            if (!Frame(visible))
            {
                Complete();
            }
        }

        private bool Frame(double visible)
        {
            var x = target.Left + (int)Math.Round(offsetX * (1 - visible));
            var y = target.Top + (int)Math.Round(offsetY * (1 - visible));
            if (needsClip && !ClipToScreen(x, y))
            {
                return false;
            }

            // A replacement shell can hide Explorer and draw separate topmost islands.
            // Stay below those windows even if the hidden taskbar changes Z order.
            var after = IsWindowVisible(taskbar) ? taskbar : new nint(-2); // HWND_NOTOPMOST
            return SetWindowPos(hwnd, after, x, y, 0, 0, 0x11);
        }

        private bool ClipToScreen(int x, int y)
        {
            var width = target.Right - target.Left;
            var height = target.Bottom - target.Top;
            var region = CreateRectRgn(
                Math.Clamp(screen.Left - x, 0, width),
                Math.Clamp(screen.Top - y, 0, height),
                Math.Clamp(screen.Right - x, 0, width),
                Math.Clamp(screen.Bottom - y, 0, height)
            );
            if (region == 0)
            {
                return false;
            }

            if (SetWindowRgn(hwnd, region, true) == 0)
            {
                DeleteObject(region);
                return false;
            }

            // Windows owns the region after a successful SetWindowRgn.
            return true;
        }

        private void Complete()
        {
            // Hide an exiting window before clearing its clip or restoring its position.
            try
            {
                completed?.Invoke();
            }
            finally
            {
                Dispose();
            }
        }

        private void Restore()
        {
            if (taskbar == 0)
            {
                return;
            }

            // WPF raises IsVisibleChanged before hiding the HWND. Hide it in the same
            // native operation that restores its position, before removing the clip.
            var flags = window.IsVisible ? 0x11u : 0x91u; // SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW
            SetWindowPos(
                hwnd,
                topmost ? new nint(-1) : new nint(-2),
                target.Left,
                target.Top,
                0,
                0,
                flags
            );
            if (needsClip)
            {
                SetWindowRgn(hwnd, 0, true);
            }
        }

        public void Dispose()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            timer.Stop();
            timer.Tick -= Render;
            clock.Stop();
            Restore();
        }
    }
}
