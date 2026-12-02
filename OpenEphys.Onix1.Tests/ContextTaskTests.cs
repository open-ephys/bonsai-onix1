using System;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    [Collection(TestDriverCollection.Name)]
    public class ContextTaskTests
    {
        // A constructor that fails must release the hardware, so that opening it again fails the same way
        // rather than because the first context still holds it.
        [Fact]
        public void Constructor_UnsupportedFirmware_ReleasesHardware()
        {
            Assert.Throws<NotSupportedException>(() => new OnixContextTask(TestDriver.Name, TestDriver.UnsupportedFirmwareIndex, ValidationLevel.Normal));

            // NB: If the first context was not disposed, it still holds the host index, and the test driver
            // refuses to open it again with ONI_ERETRIG, which ContextTask throws as an ONIException
            Assert.Throws<NotSupportedException>(() => new OnixContextTask(TestDriver.Name, TestDriver.UnsupportedFirmwareIndex, ValidationLevel.Normal));
        }

        // A context whose initialization fails after the driver has opened the hardware must release it, so
        // that opening it again fails the same way.
        [Fact]
        public void Constructor_BadDeviceTable_ReleasesHardware()
        {
            var error = Assert.Throws<oni.ONIException>(() => new GenericContextTask(TestDriver.Name, TestDriver.BadDeviceTableIndex));
            Assert.Equal(TestDriver.RepeatedDeviceIndexError, error.Number);

            // NB: If the first context was not destroyed, it still holds the host index, and the test driver
            // refuses to open it again with ONI_ERETRIG
            error = Assert.Throws<oni.ONIException>(() => new GenericContextTask(TestDriver.Name, TestDriver.BadDeviceTableIndex));
            Assert.Equal(TestDriver.RepeatedDeviceIndexError, error.Number);
        }

        // A read failure during acquisition is reported to frame observers, which may dispose the context in
        // response, as a workflow does when it is torn down by the error.
        [Fact]
        public void ReadFailure_ObserverDisposesContext_DoesNotDeadlock()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            context.WriteRegister(context.DeviceTable.Keys.First(), TestDriver.ReadFaultRegister, 1);

            using var disposed = new ManualResetEventSlim();
            context.GroupedFrames.Subscribe(_ => { }, _ =>
            {
                context.Dispose();
                disposed.Set();
            });

            context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize);
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
        }

        // An error in a frame observer is reported on the frame distribution thread, whose observer may dispose the
        // context in response, as a workflow does when it is torn down by the error. The hardware is closed when
        // Dispose returns.
        [Fact]
        public void FrameObserverFailure_ObserverDisposesContext_ClosesContext()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();

            using var disposed = new ManualResetEventSlim();
            context.GetDeviceFrames(address)
                .Select<oni.Frame, int>(_ => throw new InvalidOperationException())
                .Subscribe(_ => { }, _ =>
                {
                    context.Dispose();
                    disposed.Set();
                });

            var run = context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize);
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
            Assert.True(run.IsCompleted);

            // NB: If the context was not closed, it still holds the host index, and the test driver refuses to open
            // it again with ONI_ERETRIG
            new GenericContextTask(TestDriver.Name, TestDriver.Index).Dispose();
        }

        // A configuration action that fails when acquisition starts is reported to the operator that queued it,
        // whose observer may dispose the context in response, as a workflow does when it is torn down by the
        // error.
        [Fact]
        public void ConfigurationFailure_ObserverDisposesContext_DoesNotDeadlock()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);

            using var errorReported = new ManualResetEventSlim();
            using var disposed = new ManualResetEventSlim();

            // NB: The source does not complete, like CreateContext, since an error after completion is ignored
            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigureDirectDevice(_ => throw new InvalidOperationException())
                .Subscribe(_ => { }, _ =>
                {
                    errorReported.Set();
                    context.Dispose();
                    disposed.Set();
                });

            // NB: Not on a thread pool thread, where Dispose would run DisposeContext inline while waiting for it,
            // which does not deadlock. On another thread, so that a deadlock fails the test instead of hanging it.
            new Thread(() =>
            {
                try { context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
            Assert.True(errorReported.Wait(TimeSpan.FromSeconds(5)), "The configuration error was not reported.");
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
        }

        // A property whose current value fails to apply when acquisition starts fails the configuration action
        // that subscribed to it, which disposes the configuration made so far and reports the error to the
        // operator once the context has released its locks.
        [Fact]
        public void PropertyFailure_ObserverDisposesContext_DisposesConfiguration()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var property = new BehaviorSubject<int>(0);
            var applied = new BehaviorSubject<int>(0);

            using var errorReported = new ManualResetEventSlim();
            using var disposed = new ManualResetEventSlim();

            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigureDirectDevice((_, observer) => new CompositeDisposable(
                    applied.SubscribeSafe(observer, _ => { }),
                    property.SubscribeSafe(observer, _ => throw new InvalidOperationException())))
                .Subscribe(_ => { }, _ =>
                {
                    errorReported.Set();
                    context.Dispose();
                    disposed.Set();
                });

            // NB: Not on a thread pool thread, for the same reason as ConfigurationFailure_ObserverDisposesContext_DoesNotDeadlock
            new Thread(() =>
            {
                try { context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
            Assert.True(errorReported.Wait(TimeSpan.FromSeconds(5)), "The property error was not reported.");
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
            Assert.False(applied.HasObservers, "A subscription made before the failure was not disposed.");
            Assert.False(property.HasObservers, "The subscription that failed was not disposed.");
        }

        // A configuration that fails to dispose while a failed configuration action is undone, such as a
        // shutdown write that the hardware rejects, does not replace the error that failed the action.
        [Fact]
        public void PropertyFailure_DisposalFails_ReportsPropertyError()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var property = new BehaviorSubject<int>(0);
            var applied = new BehaviorSubject<int>(0);

            using var errorReported = new ManualResetEventSlim();
            using var disposed = new ManualResetEventSlim();
            Exception reported = null;

            // NB: The shutdown is last, as in the operators, so that the subscriptions are disposed before it throws
            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigureDirectDevice((_, observer) => new CompositeDisposable(
                    applied.SubscribeSafe(observer, _ => { }),
                    property.SubscribeSafe(observer, _ => throw new InvalidOperationException()),
                    Disposable.Create(() => throw new IOException())))
                .Subscribe(_ => { }, ex =>
                {
                    reported = ex;
                    errorReported.Set();
                    context.Dispose();
                    disposed.Set();
                });

            // NB: Not on a thread pool thread, for the same reason as ConfigurationFailure_ObserverDisposesContext_DoesNotDeadlock
            new Thread(() =>
            {
                try { context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize); }
                catch (Exception) { }
            }) { IsBackground = true }.Start();
            Assert.True(errorReported.Wait(TimeSpan.FromSeconds(5)), "The property error was not reported.");
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
            Assert.IsType<InvalidOperationException>(reported);
            Assert.False(applied.HasObservers, "A subscription made before the failure was not disposed.");
            Assert.False(property.HasObservers, "The subscription that failed was not disposed.");
        }

        // A property that fails to apply when it is changed during acquisition is reported to the operator, not
        // treated as a configuration failure. Its observer may dispose the context in response, as a workflow
        // does when it is torn down by the error.
        [Fact]
        public void LivePropertyFailure_ObserverDisposesContext_DisposesConfiguration()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var property = new BehaviorSubject<int>(0);

            using var errorReported = new ManualResetEventSlim();
            using var disposed = new ManualResetEventSlim();
            Exception reported = null;

            Observable.Never<GenericContextTask>().StartWith(context)
                .ConfigureDirectDevice((_, observer) => property.SubscribeSafe(observer, value =>
                {
                    if (value != 0) throw new InvalidOperationException();
                }))
                .Subscribe(_ => { }, ex =>
                {
                    reported = ex;
                    errorReported.Set();
                    context.Dispose();
                    disposed.Set();
                });

            context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize);
            Assert.False(errorReported.IsSet, "Applying the initial value of the property failed.");

            // NB: Not on a thread pool thread, since the error handler disposes the context on the thread that
            // sets the property, for the same reason as ConfigurationFailure_ObserverDisposesContext_DoesNotDeadlock
            new Thread(() => property.OnNext(1)) { IsBackground = true }.Start();
            Assert.True(errorReported.Wait(TimeSpan.FromSeconds(5)), "The property error was not reported.");
            Assert.True(disposed.Wait(TimeSpan.FromSeconds(5)), "Disposing the context from the error handler did not return.");
            Assert.IsType<InvalidOperationException>(reported);
            Assert.False(property.HasObservers, "The property subscription was not disposed.");
        }

        // Disposing a context that is already disposed does nothing.
        [Fact]
        public void Dispose_Twice_DoesNotThrow()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            context.Dispose();
            context.Dispose();
        }

        // Disposing a context during acquisition ends acquisition and closes the hardware before it returns.
        [Fact]
        public void Dispose_WhileRunning_ReturnsAfterContextIsClosed()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            var run = context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize);

            var dispose = new Thread(context.Dispose) { IsBackground = true };
            dispose.Start();
            Assert.True(dispose.Join(TimeSpan.FromSeconds(5)), "Dispose did not return.");

            Assert.True(run.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => context.ReadRegister(address, 0));
        }

        // A disposed context rejects register and data access instead of calling into the closed hardware.
        [Fact]
        public void HardwareAccess_AfterDispose_ThrowsObjectDisposedException()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            var address = context.DeviceTable.Keys.First();
            context.Dispose();

            Assert.Throws<ObjectDisposedException>(() => context.ReadRegister(address, 0));
            Assert.Throws<ObjectDisposedException>(() => context.WriteRegister(address, 0, 1));
            Assert.Throws<ObjectDisposedException>(() => context.Write(address, 0u));
        }

        // A disposed context cannot start acquisition.
        [Fact]
        public async Task StartAsync_AfterDispose_ThrowsObjectDisposedException()
        {
            var context = new GenericContextTask(TestDriver.Name, TestDriver.Index);
            context.Dispose();

            await Assert.ThrowsAsync<ObjectDisposedException>(
                () => context.StartAsync((int)context.MaxReadFrameSize, (int)context.MaxWriteFrameSize));
        }
    }
}
