using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    [Collection(TestDriverCollection.Name)]
    public class PreAcquisitionTests
    {
        static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
        static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(30);

        // NB: With pre-acquisition queued, StartAsync returns once the context is configured, and pre-acquisition runs
        // as the first phase of the returned run
        static Task Start(ContextTask context, CancellationToken cancellationToken = default)
        {
            return context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize, cancellationToken);
        }

        // Waits for a run that ends during pre-acquisition, and returns the error that ended it, if any
        static Exception WaitForRunEnd(Task run)
        {
            try
            {
                Assert.True(run.Wait(WaitTimeout), "The run did not end.");
                return null;
            }
            catch (AggregateException ex)
            {
                return ex.InnerException;
            }
        }

        // Starts acquisition and waits for a frame of the main acquisition, which only starts once pre-acquisition
        // has ended
        static Task StartAndWaitForAcquisition(ContextTask context)
        {
            using var acquired = new ManualResetEventSlim();
            using (context.GroupedFrames.Merge().Take(1).Subscribe(_ => acquired.Set()))
            {
                var run = Start(context);
                Assert.True(acquired.Wait(WaitTimeout), "The main acquisition did not start.");
                return run;
            }
        }

        // The first error reported to an operator's observer
        sealed class ReportedError
        {
            public Exception Error { get; private set; }

            public bool IsReported => Error != null;

            public void Report(Exception ex) => Error ??= ex;
        }

        // Queues the pre-acquisition of a device as an operator does, and returns the error it reports
        static ReportedError QueuePreAcquisition<TResult>(
            GenericContextTask context,
            uint deviceAddress,
            TimeSpan timeout,
            Func<IObservable<oni.Frame>, IObservable<TResult>> data,
            Func<GenericContextTask, IDisposable> configure = null,
            Type deviceType = null)
        {
            var reported = new ReportedError();

            // NB: The source does not complete, like CreateContext, since an error after completion is ignored
            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigurePreAcquisition(
                    deviceAddress,
                    deviceType ?? typeof(TestDevice),
                    timeout,
                    data,
                    configure ?? (_ => Disposable.Empty))
                .Subscribe(_ => { }, reported.Report);
            return reported;
        }

        // Each data sequence receives only the frames of its own device, and frame observers of the context receive
        // none of them. Disposing a configuration happens after pre-acquisition and before the main acquisition.
        [Fact]
        public void PreAcquisition_RoutesFramesToTheirDeviceOnly()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var received = addresses.Select(_ => new ConcurrentQueue<uint>()).ToArray();
            var observedFrames = 0;
            var observedBeforeAcquisition = -1;
            context.GroupedFrames.Merge().Subscribe(_ => Interlocked.Increment(ref observedFrames));

            for (int i = 0; i < addresses.Length; i++)
            {
                var queue = received[i];
                QueuePreAcquisition(context, addresses[i], LongTimeout,
                    frames => frames.Take(100).Do(frame => queue.Enqueue(frame.DeviceAddress)),
                    _ => Disposable.Create(() => observedBeforeAcquisition = Volatile.Read(ref observedFrames)));
            }

            StartAndWaitForAcquisition(context);

            for (int i = 0; i < addresses.Length; i++)
            {
                Assert.Equal(100, received[i].Count);
                Assert.All(received[i], address => Assert.Equal(addresses[i], address));
            }
            Assert.Equal(0, observedBeforeAcquisition);
        }

        // configure runs before pre-acquisition starts, and the configuration it returns is disposed once the
        // hardware has stopped, before the main acquisition starts.
        [Fact]
        public void PreAcquisition_DisposesConfigurationBeforeAcquisitionStarts()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var events = new ConcurrentQueue<string>();
            bool? runningAtDisposal = null;

            QueuePreAcquisition(context, address, LongTimeout,
                frames => frames.Take(10).Do(_ => { }, () => events.Enqueue("completed")),
                ctx =>
                {
                    events.Enqueue(ctx.Running ? "configured while running" : "configured");
                    return Disposable.Create(() =>
                    {
                        runningAtDisposal = ctx.Running;
                        events.Enqueue("disposed");
                    });
                });

            StartAndWaitForAcquisition(context);

            Assert.Equal(new[] { "configured", "completed", "disposed" }, events);
            Assert.False(runningAtDisposal);
            Assert.True(context.Running);
        }

        // An error in a data sequence is reported to the operator that queued it, whose observer may dispose
        // the context in response, as a workflow does when it is torn down by the error. It must not be reported
        // while the context holds its locks, or disposing the context deadlocks.
        [Fact]
        public void DataFailure_ObserverDisposesContext_DoesNotDeadlock()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var failure = new InvalidOperationException("Pre-acquisition failed.");
            Exception reported = null;

            using var disposed = new ManualResetEventSlim();
            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigurePreAcquisition(address, typeof(TestDevice), LongTimeout,
                    frames => frames.Take(1).Select<oni.Frame, int>(_ => throw failure),
                    _ => Disposable.Empty)
                .Subscribe(_ => { }, ex =>
                {
                    reported = ex;
                    context.Dispose();
                    disposed.Set();
                });

            // NB: Not on a thread pool thread, where Dispose would run DisposeContext inline while waiting for it,
            // which does not deadlock. On another thread, so that a deadlock fails the test instead of hanging it.
            new Thread(() => Start(context)) { IsBackground = true }.Start();
            Assert.True(disposed.Wait(WaitTimeout), "Disposing the context from the error handler did not return.");
            Assert.Same(failure, reported);

            // NB: If the context was not closed, it still holds the host index, and the test driver refuses to open
            // it again with ONI_ERETRIG
            new GenericContextTask(TestDriver.Name, TestDriver.Index).Dispose();
        }

        // A pre-acquisition whose device sends no frames fails with a timeout, reported to the operator that queued
        // it, and the main acquisition does not start.
        [Fact]
        public void DeviceSendsNoFrames_ReportsTimeout()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var timeout = TimeSpan.FromMilliseconds(200);

            // NB: Other devices keep streaming, as the heartbeat does on hardware
            var reported = QueuePreAcquisition(context, address, timeout,
                frames => frames.Take(1),
                ctx =>
                {
                    ctx.WriteRegister(address, TestDevice.ENABLE, 0);
                    return Disposable.Create(() => ctx.WriteRegister(address, TestDevice.ENABLE, 1));
                });

            var stopwatch = Stopwatch.StartNew();
            var error = Assert.IsType<TimeoutException>(WaitForRunEnd(Start(context)));
            // NB: With a margin below the timeout, since timers can fire slightly early
            Assert.InRange(stopwatch.Elapsed, timeout - TimeSpan.FromMilliseconds(50), WaitTimeout);
            Assert.True(reported.IsReported, "The timeout was not reported.");
            Assert.Same(error, reported.Error);
            Assert.False(context.Running);
        }

        // The first data sequence to fail ends pre-acquisition. Only its error is reported: the data sequences of the
        // other devices are cancelled, and their configuration is disposed.
        [Fact]
        public void DataFailure_CancelsOtherDevices()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var otherDisposed = false;

            var failing = QueuePreAcquisition(context, addresses[0], TimeSpan.FromMilliseconds(200),
                _ => Observable.Never<int>());
            var other = QueuePreAcquisition(context, addresses[1], LongTimeout,
                _ => Observable.Never<int>(),
                _ => Disposable.Create(() => otherDisposed = true));

            Assert.IsType<TimeoutException>(WaitForRunEnd(Start(context)));
            Assert.True(failing.IsReported, "The timeout was not reported.");
            Assert.IsType<TimeoutException>(failing.Error);
            Assert.False(other.IsReported, "A cancelled pre-acquisition reported an error.");
            Assert.True(otherDisposed, "The configuration of a cancelled pre-acquisition was not disposed.");
        }

        // When a data sequence fails, the data sequences of the other devices are unsubscribed once the frame tasks
        // have stopped, and code that runs on unsubscription can access the hardware.
        [Fact]
        public void DataFailure_OtherDevicesUnsubscription_CanAccessHardware()
        {
            // NB: Not disposed if the run deadlocks, since disposing would then hang the test run
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var unsubscribed = false;
            Exception unsubscriptionError = null;

            var failing = QueuePreAcquisition(context, addresses[0], TimeSpan.FromMilliseconds(200),
                _ => Observable.Never<int>());
            var other = QueuePreAcquisition(context, addresses[1], LongTimeout,
                _ => Observable.Never<int>().Finally(() =>
                {
                    try
                    {
                        context.ReadRegister(addresses[1], TestDevice.ENABLE);
                        unsubscribed = true;
                    }
                    catch (Exception ex) { unsubscriptionError = ex; }
                }));

            var error = WaitForRunEnd(Start(context));
            using (context)
            {
                Assert.IsType<TimeoutException>(error);
                Assert.Null(unsubscriptionError);
                Assert.True(unsubscribed, "The data sequence of the other device was not unsubscribed.");
                Assert.IsType<TimeoutException>(failing.Error);
                Assert.False(other.IsReported, "A cancelled pre-acquisition reported an error.");
            }
        }

        // A configuration that fails to dispose after the data sequence of another device failed is reported by its
        // own operator, while the run ends with the error of the data sequence.
        [Fact]
        public void DisposalFailure_AfterDataFailure_IsReported()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var dataFailure = new InvalidOperationException("Pre-acquisition failed.");
            var disposalFailure = new InvalidOperationException("Leaving pre-acquisition mode failed.");

            var failing = QueuePreAcquisition(context, addresses[0], LongTimeout,
                frames => frames.Take(1).Select<oni.Frame, int>(_ => throw dataFailure));
            var other = QueuePreAcquisition(context, addresses[1], LongTimeout,
                _ => Observable.Never<int>(),
                _ => Disposable.Create(() => throw disposalFailure));

            Assert.Same(dataFailure, WaitForRunEnd(Start(context)));
            Assert.Same(dataFailure, failing.Error);
            Assert.Same(disposalFailure, other.Error);
        }

        // A read failure during pre-acquisition ends the run with the read error, which is reported to frame observers
        // as during the main acquisition, not as a failure of any data sequence.
        [Fact]
        public void ReadFailure_EndsRunWithReadError()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            Exception observed = null;
            context.GroupedFrames.Subscribe(_ => { }, ex => observed = ex);

            var reported = QueuePreAcquisition(context, address, LongTimeout,
                _ => Observable.Never<int>(),
                ctx =>
                {
                    ctx.WriteRegister(address, TestDriver.ReadFaultRegister, 1);
                    return Disposable.Empty;
                });

            var error = Assert.IsType<oni.ONIException>(WaitForRunEnd(Start(context)));
            Assert.Same(error, observed);
            Assert.False(reported.IsReported, "A read failure was reported as a data failure.");
        }

        // A read failure cancels the data sequences from the frame reading thread. They are unsubscribed by the run
        // once the frame tasks have stopped, so code that runs on unsubscription does not wait for them on that
        // thread while the run waits for it.
        [Fact]
        public void ReadFailure_UnsubscriptionAccessesHardware_DoesNotDeadlock()
        {
            // NB: Not disposed if the run deadlocks, since disposing would then hang the test run
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            QueuePreAcquisition(context, address, LongTimeout,
                _ => Observable.Never<int>().Finally(() => context.ReadRegister(address, TestDevice.ENABLE)),
                ctx =>
                {
                    ctx.WriteRegister(address, TestDriver.ReadFaultRegister, 1);
                    return Disposable.Empty;
                });

            Assert.IsType<oni.ONIException>(WaitForRunEnd(Start(context)));
            context.Dispose();
        }

        // After a pre-acquisition, a frame observer of the main acquisition can still tear down the workflow, which
        // disposes the context from the frame distribution thread, without waiting on itself.
        [Fact]
        public void AcquisitionFrameObserverFailure_AfterPreAcquisition_ObserverDisposesContext()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            QueuePreAcquisition(context, address, LongTimeout, frames => frames.Take(1));

            using var disposed = new ManualResetEventSlim();
            context.GetDeviceFrames(address)
                .Select<oni.Frame, int>(_ => throw new InvalidOperationException())
                .Subscribe(_ => { }, _ =>
                {
                    context.Dispose();
                    disposed.Set();
                });

            Start(context);
            Assert.True(disposed.Wait(WaitTimeout), "Disposing the context from the error handler did not return.");

            // NB: If the context was not closed, it still holds the host index, and the test driver refuses to open
            // it again with ONI_ERETRIG
            new GenericContextTask(TestDriver.Name, TestDriver.Index).Dispose();
        }

        // An exception that escapes a frame observer during pre-acquisition ends the run right away, instead of a
        // data sequence timing out later.
        [Fact]
        public void FrameObserverFailure_EndsRunWithObserverError()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var failure = new InvalidOperationException("Frame observer failed.");

            // NB: Not through an Rx operator, which would deliver the exception to the data sequence instead
            var reported = QueuePreAcquisition(context, address, LongTimeout,
                frames => Observable.Create<int>(_ => frames.Subscribe(frame => throw failure)));

            Assert.Same(failure, WaitForRunEnd(Start(context)));
            Assert.False(reported.IsReported, "A frame observer failure was reported as a data failure.");
        }

        // A queued pre-acquisition runs once: after it fails, starting acquisition again does not run it.
        [Fact]
        public void PreAcquisitionFailure_NotRunAgainOnNextStart()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var configured = 0;
            QueuePreAcquisition(context, address, LongTimeout,
                frames => frames.Take(1).Select<oni.Frame, int>(_ => throw new InvalidOperationException()),
                _ => { Interlocked.Increment(ref configured); return Disposable.Empty; });

            Assert.IsType<InvalidOperationException>(WaitForRunEnd(Start(context)));
            StartAndWaitForAcquisition(context);

            Assert.Equal(1, configured);
            Assert.True(context.Running);
        }

        // A configure action that fails disposes the configurations of the devices queued before it, and
        // pre-acquisition does not start.
        [Fact]
        public void ConfigureFailure_DisposesEarlierConfigurations()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var failure = new InvalidOperationException("Configuration failed.");
            var earlierDisposed = false;
            var dataRequested = false;

            QueuePreAcquisition(context, addresses[0], LongTimeout,
                frames => { dataRequested = true; return frames.Take(1); },
                _ => Disposable.Create(() => earlierDisposed = true));
            var reported = QueuePreAcquisition(context, addresses[1], LongTimeout,
                frames => { dataRequested = true; return frames.Take(1); },
                _ => throw failure);

            Assert.Same(failure, WaitForRunEnd(Start(context)));
            Assert.True(reported.IsReported, "The configuration error was not reported.");
            Assert.Same(failure, reported.Error);
            Assert.True(earlierDisposed, "An earlier configuration was not disposed.");
            Assert.False(dataRequested, "A data sequence was requested after a configuration failure.");
            Assert.False(context.Running);
        }

        // A configuration that fails to dispose after a successful pre-acquisition ends the run, since the device may
        // be left in its pre-acquisition mode.
        [Fact]
        public void DisposalFailure_EndsRun()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var failure = new InvalidOperationException("Leaving pre-acquisition mode failed.");

            var reported = QueuePreAcquisition(context, address, LongTimeout,
                frames => frames.Take(1),
                _ => Disposable.Create(() => throw failure));

            Assert.Same(failure, WaitForRunEnd(Start(context)));
            Assert.True(reported.IsReported, "The disposal error was not reported.");
            Assert.Same(failure, reported.Error);
            Assert.False(context.Running);
        }

        // No lock is held while pre-acquisition waits for the data sequences, so they can access the hardware.
        [Fact]
        public void RegisterAccessFromData_Succeeds()
        {
            // NB: Not disposed if the run deadlocks, since disposing would then hang the test run
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var reads = 0;

            var reported = QueuePreAcquisition(context, address, LongTimeout,
                frames => frames.Take(1).Do(_ =>
                {
                    context.ReadRegister(address, TestDevice.ENABLE);
                    reads++;
                }));

            StartAndWaitForAcquisition(context);
            using (context)
            {
                Assert.Null(reported.Error);
                Assert.Equal(1, reads);
            }
        }

        // Frame observers of the main acquisition can still access the hardware once pre-acquisition has run.
        [Fact]
        public void RegisterAccessFromAcquisition_AfterPreAcquisition_Succeeds()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var reported = QueuePreAcquisition(context, address, LongTimeout, frames => frames.Take(1));
            var read = new ReportedError();
            using var done = new ManualResetEventSlim();
            using var subscription = context.GroupedFrames.Merge().Take(1).Subscribe(_ =>
            {
                try { context.ReadRegister(address, TestDevice.ENABLE); }
                catch (Exception ex) { read.Report(ex); }
                done.Set();
            });

            Start(context);

            Assert.True(done.Wait(WaitTimeout), "No frame was received.");
            Assert.Null(read.Error);
            Assert.False(reported.IsReported);
        }

        // StartAsync returns while pre-acquisition runs, and disposing the context cancels pre-acquisition instead of
        // waiting for the data sequences to complete or time out. Nothing is reported, and the hardware is closed when
        // Dispose returns.
        [Fact]
        public void Dispose_DuringPreAcquisition_CancelsIt()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            using var configured = new ManualResetEventSlim();
            using var released = new ManualResetEventSlim();

            var reported = QueuePreAcquisition(context, address, LongTimeout,
                _ => Observable.Never<int>(),
                _ =>
                {
                    configured.Set();
                    return Disposable.Create(released.Set);
                });

            var run = Start(context);
            Assert.True(configured.Wait(WaitTimeout), "Pre-acquisition did not start.");
            Assert.False(run.IsCompleted, "The run ended before pre-acquisition was cancelled.");

            var dispose = new Thread(context.Dispose) { IsBackground = true };
            dispose.Start();
            Assert.True(dispose.Join(WaitTimeout), "Dispose did not cancel pre-acquisition.");
            Assert.True(released.IsSet, "The pre-acquisition configuration was not disposed.");
            Assert.Null(WaitForRunEnd(run));
            Assert.False(reported.IsReported, "Cancelling pre-acquisition reported an error.");
            new GenericContextTask(TestDriver.Name, TestDriver.Index).Dispose();
        }

        // Cancelling the token passed to StartAsync, as StartAcquisition does when the workflow stops, cancels
        // pre-acquisition and ends the run without starting the main acquisition, and the context can start again.
        [Fact]
        public void CancelStart_DuringPreAcquisition_CancelsIt()
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            using var cancellation = new CancellationTokenSource();
            using var configured = new ManualResetEventSlim();
            var released = false;

            var reported = QueuePreAcquisition(context, address, LongTimeout,
                _ => Observable.Never<int>(),
                _ =>
                {
                    configured.Set();
                    return Disposable.Create(() => released = true);
                });

            var run = Start(context, cancellation.Token);
            Assert.True(configured.Wait(WaitTimeout), "Pre-acquisition did not start.");

            var stopwatch = Stopwatch.StartNew();
            cancellation.Cancel();
            Assert.Null(WaitForRunEnd(run));
            Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, WaitTimeout);
            Assert.True(released, "The pre-acquisition configuration was not disposed.");
            Assert.False(reported.IsReported, "Cancelling pre-acquisition reported an error.");
            Assert.False(context.Running);

            StartAndWaitForAcquisition(context);
            Assert.True(context.Running);
        }

        // In a linear workflow, StartAcquisition starts acquisition while the workflow subscribes, and the workflow
        // can only be stopped once subscribing returns. Subscribing returns while pre-acquisition runs, and stopping
        // the workflow, which disposes the subscription, cancels pre-acquisition.
        [Fact]
        public void StopWorkflow_DuringPreAcquisition_CancelsIt()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            using var configured = new ManualResetEventSlim();
            using var released = new ManualResetEventSlim();
            var reported = new ReportedError();

            var startAcquisition = new StartAcquisition
            {
                ReadSize = (int)context.MaxReadFrameSize,
                WriteSize = (int)context.MaxWriteFrameSize
            };
            var workflow = startAcquisition.Process(Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigurePreAcquisition(address, typeof(TestDevice), LongTimeout,
                    _ => Observable.Never<int>(),
                    _ =>
                    {
                        configured.Set();
                        return Disposable.Create(released.Set);
                    }));

            // NB: On another thread, so that a subscription blocked by pre-acquisition fails the test instead of
            // hanging it
            IDisposable subscription = null;
            var subscribe = new Thread(() => subscription = workflow.Subscribe(_ => { }, reported.Report))
            {
                IsBackground = true
            };
            subscribe.Start();
            Assert.True(subscribe.Join(WaitTimeout), "Subscribing did not return while pre-acquisition runs.");
            Assert.True(configured.Wait(WaitTimeout), "Pre-acquisition did not start.");
            Assert.False(released.IsSet, "Pre-acquisition ended before the workflow stopped.");

            subscription.Dispose();
            Assert.True(released.Wait(WaitTimeout), "Stopping the workflow did not cancel pre-acquisition.");
            Assert.False(reported.IsReported, "Cancelling pre-acquisition reported an error.");

            // NB: If the context was not closed, it still holds the host index, and the test driver refuses to open
            // it again with ONI_ERETRIG
            context.Dispose();
            new GenericContextTask(TestDriver.Name, TestDriver.Index).Dispose();
        }

        // A pre-acquisition whose device is missing, or has another type, fails acquisition start before any configure
        // action runs, with the error reported to the operator that queued it.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void InvalidDevice_ReportsErrorBeforeConfiguring(bool wrongType)
        {
            using var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var addresses = context.DeviceTable.Keys.Take(2).ToArray();
            var invalidAddress = wrongType ? addresses[1] : uint.MaxValue;
            var configured = false;

            var validReported = QueuePreAcquisition(context, addresses[0], LongTimeout,
                frames => frames.Take(1),
                _ => { configured = true; return Disposable.Empty; });
            var reported = QueuePreAcquisition(context, invalidAddress, LongTimeout,
                frames => frames.Take(1),
                deviceType: wrongType ? typeof(Heartbeat) : typeof(TestDevice));

            // NB: Thrown by StartAsync itself, not by the run it returns
            var thrown = Assert.IsType<InvalidOperationException>(Record.Exception(() => { Start(context); }));
            Assert.True(reported.IsReported, "The device error was not reported.");
            Assert.Same(thrown, reported.Error);
            Assert.False(validReported.IsReported, "The error was reported by the operator whose device is valid.");
            Assert.False(configured, "A configure action ran although a queued device is invalid.");
            Assert.False(context.Running);
        }

        // The pre-acquisition timeout is checked when the operator is built, rather than when acquisition starts.
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(int.MaxValue + 1L)]
        public void InvalidTimeout_ThrowsWhenBuilt(long milliseconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Observable.Never<GenericContextTask>()
                .ConfigurePreAcquisition(0, typeof(TestDevice), TimeSpan.FromMilliseconds(milliseconds),
                    frames => frames, _ => Disposable.Empty));
        }
    }
}
