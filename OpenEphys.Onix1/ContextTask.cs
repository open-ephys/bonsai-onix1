using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpenEphys.Onix1
{
    /// <summary>
    /// Encapsulates a single ONI context and orchestrates interaction with ONI-compliant hardware.
    /// </summary>
    /// <remarks>
    /// The <see href="https://open-ephys.github.io/ONI/">Open Neuro Interface (ONI)</see>
    /// specification describe a general purpose acquisition system architecture and programming
    /// interface for communication with a host PC. One requirement of ONI is that a host application must
    /// hold a "context" that contains handles for hardware communication, data acquisition parameters, etc.
    /// for a particular ONI Controller, such as the ONIX PCIe card. <see cref="ContextTask"/> fulfills
    /// this role for this library, with controller-specific functionality provided by derived classes such
    /// as <see cref="OnixContextTask"/>. Additionally, once data acquisition is started by the <see
    /// cref="StartAcquisition"/> operator, <see cref="ContextTask"/> performs the following:
    /// <list type="bullet">
    /// <item><description>Configures hardware settings and performs device configuration.</description></item>
    /// <item><description>Reads and distributes data from devices that produce them using a dedicated acquisition
    /// thread.</description></item>
    /// <item><description>Allows data to be written to devices that accept them.</description></item>
    /// </list>
    /// Additionally, this operator exposes important information about the underlying ONI hardware such as
    /// the device table, clock rates, and block read and write sizes. <strong>In summary, <see
    /// cref="ContextTask"/> forms a complete interface for all hardware interaction within the library: all
    /// physical interaction with the ONI controller ultimately passes through this class.</strong>
    /// </remarks>
    public abstract class ContextTask : IDisposable
    {
        readonly oni.Context ctx;

        /// <summary>
        /// Maximum amount of frames the reading queue will hold. If the queue fills or the read thread is not
        /// performant enough to fill it faster than data is produced, frame reading will throttle, filling
        /// host memory instead of user space memory.
        /// </summary>
        const int MaxQueuedFrames = 2_000_000;

        /// <summary>
        /// Timeout in ms for queue reads. This should not be critical as the read operation will cancel if
        /// the task is stopped
        /// </summary>
        const int QueueTimeoutMilliseconds = 200;

        // NB: Decouple OnNext() from hardware reads
        bool disposed;
        Thread distributionThread;
        TaskCompletionSource<bool> distributionStopped;
        Task acquisition = Task.CompletedTask;
        CancellationTokenSource collectFramesCancellation;
        event Func<ContextTask, IDisposable> ConfigureAndLatchControllerEvent;
        event Func<ContextTask, IDisposable> ConfigureAndLatchLinkEvent;
        event Func<ContextTask, IDisposable> ConfigureAndLatchDeviceEvent;
        event Func<ContextTask, IDisposable> ConfigureDirectDeviceEvent;
        readonly List<PreAcquisitionDevice> preAcquisitionDevices = new();
        readonly List<(Action<Exception> Report, Exception Error)> configurationErrors = new();

        // FrameReceived observable sequence
        readonly Subject<oni.Frame> frameReceived = new();
        readonly IConnectableObservable<IGroupedObservable<uint, oni.Frame>> groupedFrames;

        // TODO: These work for RIFFA implementation, but potentially not others!!
        readonly object readLock = new();
        readonly object writeLock = new();
        readonly object regLock = new();
        readonly object disposeLock = new();

        readonly string contextDriver;
        readonly int contextIndex;

        readonly ValidationLevel ValidationLevel;

        /// <summary>
        /// Initializes a new instance of the <see cref="ContextTask"/> class.
        /// </summary>
        /// <param name="driver"> A string specifying the device driver used to control hardware. </param>
        /// <param name="index">The index of the host interconnect between the ONI controller and host
        /// computer. For instance, 0 could correspond to a particular PCIe slot or USB port as enumerated by
        /// the operating system and translated by an <see href="https://open-ephys.github.io/ONI/">ONI</see>
        /// Device Driver Translator. A value of -1 will attempt to open the default hardware index and is
        /// useful if there is only a single ONI controller managed by the specified <paramref name="driver"/>
        /// in the host computer.</param>
        /// <param name="validationLevel">The <see cref="Onix1.ValidationLevel"/> applied during hardware
        /// interaction within this task.</param>
        internal ContextTask(string driver, int index, ValidationLevel validationLevel = ValidationLevel.Normal)
        {
            groupedFrames = frameReceived.GroupBy(frame => frame.DeviceAddress).Replay();
            groupedFrames.Connect();
            contextDriver = driver;
            contextIndex = index;
            ValidationLevel = validationLevel;
            ctx = new oni.Context(contextDriver, contextIndex);
            try
            {
                Initialize();
            }
            catch
            {
                ctx.Dispose();
                throw;
            }
        }

        private void Initialize()
        {
            SystemClockHz = ctx.SystemClockHz;
            AcquisitionClockHz = ctx.AcquisitionClockHz;
            MaxReadFrameSize = ctx.MaxReadFrameSize;
            MaxWriteFrameSize = ctx.MaxWriteFrameSize;
            DeviceTable = ctx.DeviceTable;
        }

        internal void Reset()
        {
            lock (disposeLock)
                lock (regLock)
                {
                    AssertConfigurationContext();
                    lock (readLock)
                        lock (writeLock)
                        {
                            ctx.Refresh();
                            Initialize();
                        }
                }
        }

        /// <summary>
        /// Gets the system clock rate in Hz.
        /// </summary>
        /// <remarks>
        /// This property describes the frequency of the clock governing the ONI controller. The value of this
        /// property is determined during hardware initialization.
        /// </remarks>
        public uint SystemClockHz { get; private set; }

        /// <summary>
        /// Gets the acquisition clock rate in Hz.
        /// </summary>
        /// <remarks>
        /// This property describes the frequency of the <see
        /// href="https://open-ephys.github.io/ONI/">ONI</see> Controller's Acquisition Clock, which is used
        /// to generate the <see cref="DataFrame.Clock">Clock</see> counter value included in all data frames
        /// produced by Data IO operators in this library (e.g. <see cref="NeuropixelsV1eData"/> or <see
        /// cref="Bno055Data"/>). The value of this property is determined during hardware initialization.
        /// </remarks>
        public uint AcquisitionClockHz { get; private set; }

        /// <summary>
        /// Gets the size of the largest data frame produced by any device with the acquisition system in bytes.
        /// </summary>
        /// <remarks>
        /// This number describes the the size, in bytes, of the largest <see
        /// href="https://open-ephys.github.io/ONI/">ONI</see> Data Frame produced by any device within the
        /// current device table that generates data. Therefore, it also defines the lower bound for the value
        /// of <see cref="BlockReadSize"/>. The value of this property is determined during hardware
        /// initialization.
        /// </remarks>
        public uint MaxReadFrameSize { get; private set; }

        /// <summary>
        /// Gets the size of the largest data frame consumed by any device with the acquisition system in bytes.
        /// </summary>
        /// <remarks>
        /// This number describes the the size, in bytes, of the largest <see
        /// href="https://open-ephys.github.io/ONI/">ONI</see> Data Frame consumed by any device within the
        /// current device table that accepts data. Therefore, it also defines the lower bound for the value
        /// of <see cref="BlockWriteSize"/>. The value of this property is determined during hardware
        /// initialization.
        /// </remarks>
        public uint MaxWriteFrameSize { get; private set; }

        /// <summary>
        /// Gets the device table containing the device hierarchy of the acquisition system.
        /// </summary>
        /// <remarks>
        /// This dictionary provides access to the <see href="https://open-ephys.github.io/ONI/">ONI</see>
        /// Device Table, which maps a set of fully-qualified Device Addresses to a corresponding set of
        /// Device Descriptors. The value of this property is determined during hardware initialization.
        /// </remarks>
        public Dictionary<uint, oni.Device> DeviceTable { get; private set; }

        internal IObservable<IGroupedObservable<uint, oni.Frame>> GroupedFrames => groupedFrames;

        /// <summary>
        /// Gets the sequence of <see href="https://open-ephys.github.io/ONI/">ONI</see> Data Frames produced
        /// by a particular device.
        /// </summary>
        /// <param name="deviceAddress">The fully-qualified <see
        /// href="https://open-ephys.github.io/ONI/">ONI</see> Device Address of the Device that will produce
        /// the Data Frame sequence.</param>
        /// <returns>The frame sequence produced by the device at address <paramref
        /// name="deviceAddress"/>.</returns>
        public IObservable<oni.Frame> GetDeviceFrames(uint deviceAddress)
        {
            return groupedFrames.Where(deviceFrames => deviceFrames.Key == deviceAddress).Merge();
        }

        /// <summary>
        /// Verifies that the context can currently be configured.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The context has been disposed.</exception>
        /// <exception cref="InvalidOperationException">Acquisition is running.</exception>
        protected void AssertConfigurationContext()
        {
            if (disposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }

            if (!acquisition.IsCompleted)
            {
                throw new InvalidOperationException("Configuration cannot be changed while acquisition context is running.");
            }
        }

        // NB: This is where actions that reconfigure the hub state, or otherwise change the device table
        // should be queued.
        internal void ConfigureAndLatchController(Func<ContextTask, IDisposable> configure, Action<Exception> reportError)
        {
            lock (regLock)
            {
                AssertConfigurationContext();
                ConfigureAndLatchControllerEvent += DeferErrors(configure, reportError);
            }
        }

        // NB: This is where actions that calibrate port voltage or otherwise check link lock state should be
        // queued. A hardware reset will be issued after these actions run, so they should not assume that
        // the device table is finalized or that register state will be preserved.
        internal void ConfigureAndLatchLink(Func<ContextTask, IDisposable> configure, Action<Exception> reportError)
        {
            lock (regLock)
            {
                AssertConfigurationContext();
                ConfigureAndLatchLinkEvent += DeferErrors(configure, reportError);
            }
        }

        // NB: This is where actions that configure device registers that either require a reset to take
        // effect or can survive a reset should be queued. Actions queued using this method should assume that
        // the device table is finalized and cannot be changed. A hardware reset will be issued after these
        // actions run, so registers that revert to a default value on reset will be not be preserved.
        internal void ConfigureAndLatchDevice(Func<ContextTask, IDisposable> configure, Action<Exception> reportError)
        {
            lock (regLock)
            {
                AssertConfigurationContext();
                ConfigureAndLatchDeviceEvent += DeferErrors(configure, reportError);
            }
        }

        // NB: This is where actions that configure device registers that would be defaulted by a reset should
        // be queued. Actions queued using this method should assume that the device table is finalized and
        // cannot be changed. A hardware reset will be _not_ be issued after these actions run.
        internal void ConfigureDirectDevice(Func<ContextTask, IDisposable> configure, Action<Exception> reportError)
        {
            lock (regLock)
            {
                AssertConfigurationContext();
                ConfigureDirectDeviceEvent += DeferErrors(configure, reportError);
            }
        }

        // NB: This is where actions that need a short acquisition before the main one, e.g. to let an ADC
        // calibrate, should be queued. Pre-acquisition is the first phase of the acquisition run (see
        // RunAcquisition): it runs after all other stages, once StartAsync has returned, and before controller
        // synchronization and the frame clock reset. All the queued devices share a single acquisition:
        // - The device must exist at its address and have the expected type and firmware version. This is
        //   checked by StartAsync, which fails if it does not
        // - configure runs, in queuing order, right before pre-acquisition starts. It may access the hardware,
        //   and so may the disposal of the configuration it returns, which runs right after pre-acquisition
        //   stops. Use it to enter and leave the device's pre-acquisition mode
        // - data receives the frames of the device at deviceAddress (for a passthrough device, the address and
        //   type of the device whose frames carry its data). The sequence it returns must complete within
        //   timeout, counted from just before acquisition starts, so allow a few ms for the start itself.
        //   Frames are disposed right after they are delivered, so copy anything needed from them. Its values
        //   are ignored. It may access the hardware, since no lock is held while pre-acquisition waits for it
        // - A data sequence that fails, by timing out or with an error, ends pre-acquisition and the run, so the
        //   main acquisition does not start. Its error is reported through reportError, and the data sequences
        //   of the other devices are cancelled. So is an error disposing the configuration, which also ends the
        //   run, since the device may be left in its pre-acquisition mode. A failure of the hardware, such as
        //   reading frames, is reported to frame observers instead, as during the main acquisition
        // - Cancelling the run, through the token passed to StartAsync or by disposing this context, ends
        //   pre-acquisition without waiting for the data sequences, which are cancelled, and reports no error
        internal void ConfigurePreAcquisition<TResult>(
            uint deviceAddress,
            Type deviceType,
            TimeSpan timeout,
            Func<IObservable<oni.Frame>, IObservable<TResult>> data,
            Func<ContextTask, IDisposable> configure,
            Action<Exception> reportError)
        {
            lock (regLock)
            {
                AssertConfigurationContext();
                preAcquisitionDevices.Add(new PreAcquisitionDevice
                {
                    DeviceAddress = deviceAddress,
                    DeviceType = deviceType,
                    Timeout = timeout,
                    Data = frames => data(frames).IgnoreElements().Select(_ => Unit.Default),
                    Configure = configure, // NB: Its errors are collected by RunPreAcquisition
                    ReportError = reportError
                });
            }
        }

        sealed class PreAcquisitionDevice
        {
            public uint DeviceAddress;
            public Type DeviceType;
            public TimeSpan Timeout;
            public Func<IObservable<oni.Frame>, IObservable<Unit>> Data;
            public Func<ContextTask, IDisposable> Configure;
            public Action<Exception> ReportError;
        }

        // NB: Errors raised by a configuration action, or by disposing the configuration it returns, are
        // reported by ReportConfigurationErrors once no lock is held, since the operator that queued the action
        // may respond by disposing this context. The action and its disposal always run while holding regLock.
        Func<ContextTask, IDisposable> DeferErrors(Func<ContextTask, IDisposable> configure, Action<Exception> reportError)
        {
            return context =>
            {
                IDisposable configuration;
                try
                {
                    configuration = configure(context);
                }
                catch (Exception ex)
                {
                    configurationErrors.Add((reportError, ex));
                    throw;
                }

                return Disposable.Create(() =>
                {
                    try { configuration.Dispose(); }
                    catch (Exception ex)
                    {
                        configurationErrors.Add((reportError, ex));
                    }
                });
            };
        }

        void ReportConfigurationErrors()
        {
            (Action<Exception> Report, Exception Error)[] errors;
            lock (regLock)
            {
                errors = configurationErrors.ToArray();
                configurationErrors.Clear();
            }

            foreach (var (report, error) in errors)
            {
                report(error);
            }
        }

        private IDisposable ConfigureContext()
        {
            var controllerConfigureAndLatchAction = Interlocked.Exchange(ref ConfigureAndLatchControllerEvent, null);
            var linkConfigureAndLatchAction = Interlocked.Exchange(ref ConfigureAndLatchLinkEvent, null);
            var deviceConfigureAndLatchAction = Interlocked.Exchange(ref ConfigureAndLatchDeviceEvent, null);
            var deviceConfigureDirectAction = Interlocked.Exchange(ref ConfigureDirectDeviceEvent, null);
            var disposable = new StackDisposable();

            using (ValidationScope.Enter(ValidationLevel)) // NB: makes Level available to code with no ContextTask reference via ValidationScope.Level
            {
                ConfigureAndLatch(disposable, controllerConfigureAndLatchAction);
                ConfigureAndLatch(disposable, linkConfigureAndLatchAction);
                ConfigureAndLatch(disposable, deviceConfigureAndLatchAction);
                ConfigureDirect(disposable, deviceConfigureDirectAction); // NB: This should be called after all latching actions
            }
            return disposable;
        }

        void ConfigureAndLatch(StackDisposable disposable, Func<ContextTask, IDisposable> action)
        {
            if (action is null) return;

            try
            {
                foreach (var selector in action.GetInvocationList().Cast<Func<ContextTask, IDisposable>>())
                {
                    // NB: perform configuration action and push resulting IDisposable onto stack
                    disposable.Push(selector(this));
                }
            }
            catch
            {
                disposable.Dispose();
                throw;
            }
            finally
            {
                Reset();
            }
        }

        void ConfigureDirect(StackDisposable disposable, Func<ContextTask, IDisposable> action)
        {
            if (action is null) return;

            try
            {
                foreach (var selector in action.GetInvocationList().Cast<Func<ContextTask, IDisposable>>())
                {
                    // NB: perform configuration action and push resulting IDisposable onto stack
                    disposable.Push(selector(this));
                }
            }
            catch
            {
                disposable.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Gets a value indicating whether the frame clock is reset when acquisition starts.
        /// </summary>
        /// <remarks>The default implementation returns <see langword="true"/>.</remarks>
        /// <returns><see langword="true"/> if the frame clock is reset on acquisition start; otherwise, <see langword="false"/>.</returns>
        protected virtual bool GetFrameClockResetOnStart() => true;

        /// <summary>
        /// Performs synchronization between multiple ONI controllers, if applicable and configured in the hardware.
        /// This method is called after the context is configured and before acquisition starts.
        /// </summary>
        /// <remarks>The default implementation does nothing.</remarks>
        protected virtual void PerformControllerSynchronization() { }

        internal Task StartAsync(int blockReadSize, int blockWriteSize, CancellationToken cancellationToken = default)
        {
            try
            {
                lock (disposeLock)
                    lock (regLock)
                    {
                        if (disposed)
                        {
                            throw new ObjectDisposedException(GetType().FullName);
                        }

                        if (!acquisition.IsCompleted)
                        {
                            throw new InvalidOperationException("Acquisition already running in the current context.");
                        }

                        // NB: Taken with the other configuration stages, so that they are consumed even if
                        // configuration fails
                        var preAcquisition = preAcquisitionDevices.ToArray();
                        preAcquisitionDevices.Clear();

                        // NB: Configure context before starting acquisition or the the settings (e.g. Block read
                        // and write sizes) will not be respected
                        var contextConfiguration = ConfigureContext();

                        try
                        {
                            // set block read and write size
                            ctx.BlockReadSize = blockReadSize;
                            ctx.BlockWriteSize = blockWriteSize;

                            // NB: The device table is final once the latching stages have run
                            using (ValidationScope.Enter(ValidationLevel))
                            {
                                ValidatePreAcquisitionDevices(preAcquisition);
                            }

                            // NB: With pre-acquisition, the run starts the hardware once pre-acquisition ends
                            if (preAcquisition.Length == 0)
                            {
                                PerformControllerSynchronization();
                                ctx.Start(GetFrameClockResetOnStart());
                            }
                        }
                        catch (oni.ONIException ex) when (ex.Number == -20)
                        {
                            lock (regLock)
                            {
                                ctx.Stop();
                                contextConfiguration.Dispose();
                            }
                            throw new InvalidOperationException($"The requested read size of {blockReadSize} bytes is too small for the current " +
                                $"hardware configuration, which requires at least {ctx.MaxReadFrameSize} bytes.", ex);
                        }
                        catch (oni.ONIException ex) when (ex.Number == -24)
                        {
                            lock (regLock)
                            {
                                ctx.Stop();
                                contextConfiguration.Dispose();
                            }
                            throw new InvalidOperationException($"The requested write size of {blockWriteSize} bytes is too small for the current " +
                                $"hardware configuration, which requires at least {ctx.MaxWriteFrameSize} bytes.", ex);
                        }
                        catch
                        {
                            lock (regLock)
                            {
                                ctx.Stop();
                                contextConfiguration.Dispose();
                            }
                            throw;
                        }

                        // TODO: If during the creation of of collectFramesCancellation, distributionStopped, or the
                        // frame tasks an exception is thrown, contextConfiguration will not be disposed. The process
                        // will need to be restarted to get out of deadlock
                        collectFramesCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        distributionStopped = new TaskCompletionSource<bool>();
                        return acquisition = RunAcquisition(contextConfiguration, preAcquisition, collectFramesCancellation);
                    }
            }
            finally
            {
                ReportConfigurationErrors();
            }
        }

        // NB: The acquisition run: pre-acquisition, if any device queued one, then the main acquisition, then a single
        // teardown however the run ends. Called by StartAsync while holding disposeLock and regLock, once the context is
        // configured. Without pre-acquisition, StartAsync has already started the hardware, and the frame tasks start
        // before this returns. With pre-acquisition, everything else runs on a dedicated thread, so that StartAsync
        // returns right away and the run can be cancelled while pre-acquisition waits for its devices, by the token
        // passed to StartAsync (e.g. when the workflow stops) or by Dispose, both of which cancel cancellation.
        //
        // The returned task completes once the hardware has stopped and the configuration is disposed. It fails with
        // the error that ended pre-acquisition, if any. Errors are reported as they are for the main acquisition: those
        // of a device to the operator that queued it, the others to frame observers, after regLock is released.
        Task RunAcquisition(
            IDisposable contextConfiguration,
            PreAcquisitionDevice[] preAcquisition,
            CancellationTokenSource cancellation)
        {
            BlockingCollection<oni.Frame> frameQueue = null;
            Exception preAcquisitionError = null;

            // NB: Frame distribution has stopped when its task completes, or when it disposes this context (see Dispose)
            Task StartFrames()
            {
                frameQueue = new BlockingCollection<oni.Frame>(MaxQueuedFrames);
                var (readFrames, distributeFrames) = StartFrameTasks(frameReceived, frameQueue, cancellation);
                return Task.WhenAll(Task.WhenAny(distributeFrames, distributionStopped.Task), readFrames);
            }

            var frames = preAcquisition.Length == 0 ? StartFrames() : Task.Factory.StartNew(() =>
            {
                using (ValidationScope.Enter(ValidationLevel))
                {
                    try { preAcquisitionError = RunPreAcquisition(preAcquisition, cancellation.Token); }
                    catch (Exception ex)
                    {
                        preAcquisitionError = ex;
                        throw;
                    }
                }

                if (preAcquisitionError != null || cancellation.IsCancellationRequested)
                {
                    return Task.CompletedTask;
                }

                lock (regLock)
                {
                    PerformControllerSynchronization();
                    ctx.Start(GetFrameClockResetOnStart());
                }
                return StartFrames();
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

            return frames.ContinueWith(task =>
            {
                lock (regLock)
                {
                    cancellation.Dispose();
                    collectFramesCancellation = null;
                    if (frameQueue != null) ReleaseFrames(frameQueue);
                    ctx.Stop();

                    contextConfiguration.Dispose();
                    acquisition = Task.CompletedTask;
                }

                // NB: Reported after acquisition is marked complete and regLock is released, since an
                // observer may respond by disposing this context, which waits for both.
                ReportConfigurationErrors();
                if (task.IsFaulted && task.Exception is AggregateException ex)
                {
                    var error = ex.InnerExceptions.Count == 1 ? ex.InnerExceptions[0] : ex;
                    frameReceived.OnError(error);
                }

                if (preAcquisitionError != null)
                {
                    ExceptionDispatchInfo.Capture(preAcquisitionError).Throw();
                }
            });
        }

        // NB: Called by StartAsync while holding regLock, so that a missing device fails acquisition start before any
        // pre-acquisition configure action runs. The error is reported to the operator that queued the device.
        void ValidatePreAcquisitionDevices(PreAcquisitionDevice[] devices)
        {
            foreach (var device in devices)
            {
                try { this.GetDeviceContext(device.DeviceAddress, device.DeviceType); }
                catch (Exception ex)
                {
                    configurationErrors.Add((device.ReportError, ex));
                    throw;
                }
            }
        }

        // NB: Runs a single acquisition shared by every device queued by ConfigurePreAcquisition, on the run's
        // dedicated thread, with the block sizes set and the hardware stopped, and returns with the hardware stopped
        // again. regLock is held only around each step that needs it, never while waiting for the data sequences, so
        // that they and the rest of the workflow may access the hardware, and Dispose can cancel the run.
        //
        // The errors of a device, from its configure action, its data sequence or the disposal of its configuration,
        // are added to configurationErrors, to be reported to the operator that queued it, and the first one is
        // returned. A failure of the hardware, or of a frame observer, is thrown instead. Cancellation returns null.
        Exception RunPreAcquisition(PreAcquisitionDevice[] devices, CancellationToken cancellationToken)
        {
            var errors = new List<(Action<Exception> Report, Exception Error)>();
            var configurations = new Stack<(Action<Exception> Report, IDisposable Configuration)>(devices.Length);
            try
            {
                lock (regLock)
                {
                    foreach (var device in devices)
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        try { configurations.Push((device.ReportError, device.Configure(this))); }
                        catch (Exception ex)
                        {
                            errors.Add((device.ReportError, ex));
                            break;
                        }
                    }
                }

                if (errors.Count == 0 && !cancellationToken.IsCancellationRequested)
                {
                    var failure = AcquirePreAcquisitionData(devices, cancellationToken);
                    if (failure.Error != null) errors.Add(failure);
                }
            }
            finally
            {
                // NB: In reverse order, attempting every disposal, once the hardware has stopped
                lock (regLock)
                {
                    while (configurations.Count > 0)
                    {
                        var (report, configuration) = configurations.Pop();
                        try { configuration?.Dispose(); }
                        catch (Exception ex) { errors.Add((report, ex)); }
                    }

                    configurationErrors.AddRange(errors);
                }
            }

            // NB: Either the failure of a configure action or of a data sequence, or an error disposing a configuration,
            // which may have left its device in pre-acquisition mode
            return errors.Count > 0 ? errors[0].Error : null;
        }

        // NB: Starts the hardware, delivers frames to the data sequences until all of them complete, one of them fails,
        // or the run is cancelled, then stops the hardware. Returns the first failure of a data sequence, together with
        // the error reporter of its device, and throws a failure of the hardware or of a frame observer.
        (Action<Exception> Report, Exception Error) AcquirePreAcquisitionData(
            PreAcquisitionDevice[] devices,
            CancellationToken cancellationToken)
        {
            // NB: Completes with the first failure of a data sequence, or with no error once all of them complete
            var dataDone = new TaskCompletionSource<(Action<Exception> Report, Exception Error)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var frames = new Subject<oni.Frame>();
            using var frameCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // NB: Subscribed before the hardware starts, so that no frame is missed. A failure does not end the merged
            // sequence, so that the other data sequences are unsubscribed by this thread, at the end of this block, once
            // the frame tasks have stopped, rather than by the thread that delivered the failure.
            using (devices
                .Select(device => GetPreAcquisitionData(device, frames))
                .Merge()
                .Subscribe(failure => dataDone.TrySetResult(failure), () => dataDone.TrySetResult(default)))
            {
                lock (regLock)
                {
                    ctx.Start(false); // NB: The frame clock is reset, if needed, when the main acquisition starts
                }

                try
                {
                    // NB: Frame distribution also stops by itself when frame reading fails or a frame observer throws.
                    // Cancellation stops the frame tasks once the current read returns, which the hardware heartbeat
                    // guarantees.
                    var frameQueue = new BlockingCollection<oni.Frame>(MaxQueuedFrames);
                    var (readTask, distributeTask) = StartFrameTasks(frames, frameQueue, frameCancellation);
                    try
                    {
                        Task.WaitAny(new[] { dataDone.Task, distributeTask }, cancellationToken);
                    }
                    catch (OperationCanceledException) { } // NB: The run was cancelled
                    finally
                    {
                        frameCancellation.Cancel();

                        // NB: As in the main acquisition, frame distribution has also stopped once it disposes this
                        // context, which waits for the run
                        try { Task.WhenAll(Task.WhenAny(distributeTask, distributionStopped.Task), readTask).Wait(); }
                        catch (AggregateException) { } // NB: Thrown below
                        ReleaseFrames(frameQueue);
                    }

                    // NB: The read error first, since it also stops frame distribution. Each task fails with a
                    // single exception.
                    var frameTaskError = readTask.Exception ?? distributeTask.Exception;
                    if (frameTaskError != null) ExceptionDispatchInfo.Capture(frameTaskError.InnerException).Throw();
                }
                finally
                {
                    lock (regLock)
                    {
                        ctx.Stop();
                    }
                }
            }

            // NB: Not completed if the run was cancelled before every data sequence completed
            return dataDone.Task.IsCompleted ? dataDone.Task.Result : default;
        }

        // NB: Connects the device's data sequence to the frames of its device, with its timeout. Its failure, including
        // a timeout, is produced as a value, together with the device's error reporter, and the sequence completes
        // when the data sequence does. Deferred, so that Data is called on subscription and an exception it throws is
        // a failure of the sequence. Data has no values, so the timeout counts from subscription, right before
        // acquisition starts.
        static IObservable<(Action<Exception> Report, Exception Error)> GetPreAcquisitionData(
            PreAcquisitionDevice device,
            IObservable<oni.Frame> frames)
        {
            var timeoutError = new TimeoutException(
                $"The pre-acquisition of the {device.DeviceType.Name} device at address {device.DeviceAddress} did not " +
                $"complete within {device.Timeout.TotalMilliseconds} ms.");

            return Observable.Defer(() => device.Data(frames.Where(frame => frame.DeviceAddress == device.DeviceAddress)))
                .Timeout(device.Timeout, Observable.Throw<Unit>(timeoutError))
                .Select(_ => default((Action<Exception>, Exception)))
                .Catch((Exception ex) => Observable.Return((device.ReportError, ex)));
        }

        // NB: Reads frames from hardware into frameQueue and delivers them to observer from a second task, decoupling
        // OnNext from hardware reads. A read failure cancels both tasks. Used by both the main acquisition and
        // pre-acquisition, which never run at the same time.
        (Task ReadFrames, Task DistributeFrames) StartFrameTasks(
            IObserver<oni.Frame> observer,
            BlockingCollection<oni.Frame> frameQueue,
            CancellationTokenSource cancellation)
        {
            var collectFramesToken = cancellation.Token;
            var read = Task.Factory.StartNew(() =>
            {
                try
                {
                    while (!collectFramesToken.IsCancellationRequested)
                    {
                        // NB: This is a blocking call and there is no safe way to terminate it
                        // other than ending the process. For this reason, it is the job of the
                        // hardware to provide enough data (e.g. through a HeartbeatDevice") for
                        // this call to return.
                        oni.Frame frame;
                        try { frame = ReadFrame(); }
                        catch (Exception)
                        {
                            cancellation.Cancel();
                            throw;
                        }
                        try { frameQueue.Add(frame, collectFramesToken); }
                        catch (OperationCanceledException)
                        {
                            frame.Dispose();
                            throw;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
#if DEBUG
                    Console.WriteLine("Frame collection task has been cancelled by " + this.GetType());
#endif
                }
            },
            collectFramesToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

            var distribute = Task.Factory.StartNew(() =>
            {
                distributionThread = Thread.CurrentThread;
                try
                {
                    while (!collectFramesToken.IsCancellationRequested)
                    {
                        if (frameQueue.TryTake(out oni.Frame frame, QueueTimeoutMilliseconds, collectFramesToken))
                        {
                            observer.OnNext(frame);
                            frame.Dispose();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
#if DEBUG
                    // NB: If the thread stops no frame has been collected
                    Console.WriteLine("Frame distribution task has been cancelled by " + this.GetType());
#endif
                }
            },
            collectFramesToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

            return (read, distribute);
        }

        // Clear queue and free memory
        static void ReleaseFrames(BlockingCollection<oni.Frame> frameQueue)
        {
            while (frameQueue.Count > 0)
            {
                var frame = frameQueue.Take();
                frame.Dispose();
            }
            frameQueue.Dispose();
        }

        #region oni.Context Properties

        /// <summary>
        /// Gets the data acquisition run state.
        /// </summary>
        /// <remarks>
        /// A value of true indicates that data is being acquired by the host computer from the host
        /// controller. False indicates that the host computer is not collecting data from the controller and
        /// that the controller memory remains cleared.
        /// </remarks>
        internal bool Running => ctx.Running;

        internal int HardwareAddress
        {
            get => ctx.HardwareAddress;
            set => ctx.HardwareAddress = value;
        }

        /// <summary>
        /// Gets the number of bytes read per cycle of the <see cref="ContextTask"/>'s acquisition thread.
        /// </summary>
        /// <inheritdoc cref = "StartAcquisition.ReadSize"/>
        public int BlockReadSize => ctx.BlockReadSize;

        /// <summary>
        /// Gets the number of bytes that are pre-allocated for writing data to hardware.
        /// </summary>
        /// <inheritdoc cref = "StartAcquisition.WriteSize"/>
        public int BlockWriteSize => ctx.BlockWriteSize;

        /// <summary>
        /// Sets a custom option for the underlying <see cref="oni.Context"/>. The meaning of the option and value is implementation-specific.
        /// </summary>
        /// <param name="option">The option to set.</param>
        /// <param name="value">The value to set for the option.</param>
        protected void SetCustomOption(int option, int value) => ctx.SetCustomOption(option, value);

        /// <summary>
        /// Gets a custom option for the underlying <see cref="oni.Context"/>. The meaning of the option is implementation-specific.
        /// </summary>
        /// <param name="option">The option to get.</param>
        /// <returns>The value of the specified option.</returns>
        protected int GetCustomOption(int option) => ctx.GetCustomOption(option);

        /// <summary>
        /// Resets the frame clock for the underlying <see cref="oni.Context"/> and ONI controller.
        /// </summary>
        protected void ResetFrameClock() => ctx.ResetFrameClock();


        // NB: This is for actions that require synchronized register access and might
        // be called asynchronously with context dispose
        internal void EnsureContext(Action action)
        {
            lock (disposeLock)
            {
                if (!disposed)
                {
                    action();
                }
            }
        }

        internal uint ReadRegister(uint deviceAddress, uint registerAddress)
        {
            lock (regLock)
            {
                return ctx.ReadRegister(deviceAddress, registerAddress);
            }
        }

        internal void WriteRegister(uint deviceAddress, uint registerAddress, uint value)
        {
            lock (regLock)
            {
                ctx.WriteRegister(deviceAddress, registerAddress, value);
            }
        }

        /// <summary>
        /// Reads a single <see cref="oni.Frame"/> from the controller.
        /// </summary>
        /// <returns>The <see cref="oni.Frame"/> read from the controller.</returns>
        private oni.Frame ReadFrame()
        {
            lock (readLock)
            {
                return ctx.ReadFrame();
            }
        }

        internal void Write<T>(uint deviceAddress, T data) where T : unmanaged
        {
            lock (writeLock)
            {
                ctx.Write(deviceAddress, data);
            }
        }

        internal void Write<T>(uint deviceAddress, T[] data) where T : unmanaged
        {
            lock (writeLock)
            {
                ctx.Write(deviceAddress, data);
            }
        }

        internal void Write(uint deviceAddress, IntPtr data, int dataSize)
        {
            lock (writeLock)
            {
                ctx.Write(deviceAddress, data, dataSize);
            }
        }

        internal oni.Hub GetHub(uint deviceAddress)
        {
            lock (regLock)
            {
                return ctx.GetHub(deviceAddress);
            }
        }

        #endregion

        private void DisposeContext()
        {
            lock (disposeLock)
                lock (regLock)
                    lock (readLock)
                        lock (writeLock)
                        {
                            ctx.Dispose();
                        }
        }

        /// <summary>
        /// Dispose the <see cref="ContextTask"/> and free all resources.
        /// </summary>
        public void Dispose()
        {
            Task disposeContextContinuation;
            lock (disposeLock)
                lock (regLock)
                {
                    disposed = true;
                    disposeContextContinuation = acquisition.ContinueWith(_ => DisposeContext());
                    collectFramesCancellation?.Cancel();

                    // NB: Disposing from frame distribution, e.g. when an error in a frame observer tears down the
                    // workflow. That thread cannot complete until this returns, but it delivers no more frames since
                    // acquisition is cancelled, so acquisition ends when frame reading stops, which the hardware
                    // heartbeat guarantees.
                    if (Thread.CurrentThread == distributionThread)
                    {
                        distributionStopped.TrySetResult(true);
                    }
                }

            disposeContextContinuation.GetAwaiter().GetResult();
            GC.SuppressFinalize(this);
        }
    }
}
