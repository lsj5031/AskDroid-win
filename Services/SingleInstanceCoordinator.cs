using System;
using System.Threading;

namespace AskDroid.Services;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const string MutexName = @"Local\AskDroid-SingleInstance";
    private const string ActivationEventName = @"Local\AskDroid-ActivationRequested";

    private readonly EventWaitHandle _activationEvent;
    private readonly EventWaitHandle _stopEvent = new(false, EventResetMode.ManualReset);
    private readonly Mutex _mutex;
    private Thread? _listener;
    private bool _disposed;

    private SingleInstanceCoordinator(
        EventWaitHandle activationEvent,
        Mutex mutex,
        bool isFirstInstance)
    {
        _activationEvent = activationEvent;
        _mutex = mutex;
        IsFirstInstance = isFirstInstance;
    }

    public bool IsFirstInstance { get; }

    public static SingleInstanceCoordinator Create() =>
        Create(MutexName, ActivationEventName);

    internal static SingleInstanceCoordinator Create(string mutexName, string activationEventName)
    {
        // The event is created first so a process that loses the mutex race can
        // signal immediately; an auto-reset event retains that signal until the
        // winning process has finished constructing its HUD and starts waiting.
        var activationEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            activationEventName);

        try
        {
            var mutex = new Mutex(initiallyOwned: false, mutexName, out var createdNew);
            return new SingleInstanceCoordinator(activationEvent, mutex, createdNew);
        }
        catch
        {
            activationEvent.Dispose();
            throw;
        }
    }

    public void SignalExistingInstance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _activationEvent.Set();
    }

    public void StartListening(Action activationRequested)
    {
        ArgumentNullException.ThrowIfNull(activationRequested);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsFirstInstance)
            throw new InvalidOperationException("Only the first instance can listen for activation.");
        if (_listener is not null)
            throw new InvalidOperationException("The activation listener has already started.");

        _listener = new Thread(() => Listen(activationRequested))
        {
            IsBackground = true,
            Name = "AskDroid activation listener",
        };
        _listener.Start();
    }

    private void Listen(Action activationRequested)
    {
        var handles = new WaitHandle[] { _activationEvent, _stopEvent };

        while (WaitHandle.WaitAny(handles) == 0)
        {
            try
            {
                activationRequested();
            }
            catch (InvalidOperationException) when (_stopEvent.WaitOne(0))
            {
                return;
            }
            catch (ObjectDisposedException) when (_stopEvent.WaitOne(0))
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stopEvent.Set();
        _listener?.Join();
        _activationEvent.Dispose();
        _stopEvent.Dispose();
        _mutex.Dispose();
    }
}
