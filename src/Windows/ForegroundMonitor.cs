using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AiQuotaPet.Contracts;
using AiQuotaPet.Rules;

namespace AiQuotaPet.Windows
{
    public sealed class RawForegroundEvent
    {
        public IntPtr EventHandle { get; set; }
        public DateTime HookTimestampUtc { get; set; }
        public int ProcessId { get; set; }
        public string ProcessName { get; set; }
        public IntPtr ForegroundAtDelivery { get; set; }
    }

    public sealed class ForegroundMonitor : IDisposable
    {
        private readonly int _settleQuietMs;
        private readonly ConcurrentQueue<RawForegroundEvent> _queue = new ConcurrentQueue<RawForegroundEvent>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly ManualResetEventSlim _hookReady = new ManualResetEventSlim(false);
        private Thread _hookThread;
        private Thread _consumerThread;
        private int _hookThreadId;
        private IntPtr _hookHandle = IntPtr.Zero;
        private Win32Native.WinEventDelegate _hookDelegate;
        private volatile bool _stopping;
        private bool _disposed;
        private IntPtr _lastEmittedHwnd = IntPtr.Zero;

        public event Action<WindowFacts> ForegroundSettled;
        public event Action<RawForegroundEvent> RawEventObserved;
        public long TotalHookCallbacks { get; private set; }
        public long SettledEventsEmitted { get; private set; }

        public ForegroundMonitor(int settleQuietMs)
        {
            _settleQuietMs = settleQuietMs > 10 ? settleQuietMs : 90;
        }

        public bool HookInstalled { get { return _hookHandle != IntPtr.Zero; } }

        public void Start()
        {
            if (_hookThread != null) return;
            _hookThread = new Thread(HookThreadMain) { IsBackground = true, Name = "AiQuotaPet.WinEventHook" };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();
            _hookReady.Wait(5000);

            _consumerThread = new Thread(ConsumerLoop) { IsBackground = true, Name = "AiQuotaPet.ForegroundDispatch" };
            _consumerThread.Start();
        }

        private void HookThreadMain()
        {
            _hookThreadId = Win32Native.GetCurrentThreadId();
            _hookDelegate = OnWinEvent; // Keep strong reference for the lifetime of the hook.
            IntPtr hook = Win32Native.SetWinEventHook(
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _hookDelegate,
                0,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT);
            _hookHandle = hook;
            _hookReady.Set();

            if (hook != IntPtr.Zero)
            {
                Win32Native.MSG msg;
                while (!_stopping)
                {
                    int r = Win32Native.GetMessage(out msg, IntPtr.Zero, 0, 0);
                    if (r <= 0) break;
                    Win32Native.TranslateMessage(ref msg);
                    Win32Native.DispatchMessage(ref msg);
                }
            }

            if (_hookHandle != IntPtr.Zero)
            {
                try { Win32Native.UnhookWinEvent(_hookHandle); } catch { }
                _hookHandle = IntPtr.Zero;
            }
        }

        private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_stopping || hwnd == IntPtr.Zero) return;
            if (idObject != 0 && idObject != -4) return; // OBJID_WINDOW = 0 or -4; ignore caret/object children

            TotalHookCallbacks++;
            IntPtr currentFg = Win32Native.GetForegroundWindow();
            _queue.Enqueue(new RawForegroundEvent
            {
                EventHandle = hwnd,
                HookTimestampUtc = DateTime.UtcNow,
                ForegroundAtDelivery = currentFg
            });
            _wake.Set();
        }

        private void ConsumerLoop()
        {
            while (!_stopping)
            {
                _wake.WaitOne(250);
                if (_stopping) break;

                var batch = new List<RawForegroundEvent>();
                RawForegroundEvent item;
                while (_queue.TryDequeue(out item)) batch.Add(item);

                if (batch.Count > 0)
                {
                    // Brief quiet window to coalesce focus churn (e.g. quick-window -> target app).
                    var lastSeen = batch[batch.Count - 1].HookTimestampUtc;
                    var deadline = DateTime.UtcNow.AddMilliseconds(220);
                    while ((DateTime.UtcNow - lastSeen).TotalMilliseconds < _settleQuietMs && DateTime.UtcNow < deadline && !_stopping)
                    {
                        Thread.Sleep(15);
                        while (_queue.TryDequeue(out item)) { batch.Add(item); lastSeen = item.HookTimestampUtc; }
                    }

                    foreach (var e in batch)
                    {
                        try
                        {
                            int pid = 0;
                            if (Win32Native.GetWindowThreadProcessId(e.EventHandle, out pid) != 0)
                            {
                                e.ProcessId = pid;
                                e.ProcessName = SafeProcessName(pid);
                            }
                        }
                        catch { }
                        var rawHandler = RawEventObserved;
                        if (rawHandler != null) rawHandler(e);
                    }
                }

                // Sample current foreground after settling so stale callbacks cannot pull us back,
                // and also catch a lost hook callback via a cheap foreground-handle reconciliation.
                IntPtr fg = Win32Native.GetForegroundWindow();
                if (fg == IntPtr.Zero) continue;
                if (batch.Count == 0 && fg == _lastEmittedHwnd) continue;
                _lastEmittedHwnd = fg;
                WindowFacts facts = FactsFromHandle(fg);
                SettledEventsEmitted++;
                var settled = ForegroundSettled;
                if (settled != null) settled(facts);
            }
        }

        public static WindowFacts FactsFromHandle(IntPtr hwnd)
        {
            var facts = new WindowFacts { Handle = hwnd, TimestampUtc = DateTime.UtcNow };
            if (hwnd == IntPtr.Zero) return facts;
            int pid;
            Win32Native.GetWindowThreadProcessId(hwnd, out pid);
            facts.ProcessId = pid;
            facts.IsOwnWindow = pid == Process.GetCurrentProcess().Id;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    facts.ProcessName = p.ProcessName;
            }
            catch { facts.ProcessName = "unknown"; }
            facts.NormalizedProcessName = ProcessNameNormalizer.Normalize(facts.ProcessName);
            return facts;
        }

        private static string SafeProcessName(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return "unknown"; }
        }

        public WindowFacts ReadCurrentForeground()
        {
            return FactsFromHandle(Win32Native.GetForegroundWindow());
        }

        public static IntPtr FindForegroundOrMainWindow(string processName)
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                using (p)
                {
                    if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;
            if (_hookThreadId != 0) Win32Native.PostThreadMessage(_hookThreadId, Win32Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (_hookThread != null && !_hookThread.Join(3000)) { }
            _wake.Set();
            if (_consumerThread != null) _consumerThread.Join(3000);
            try { _wake.Dispose(); } catch { }
            try { _hookReady.Dispose(); } catch { }
        }
    }
}
