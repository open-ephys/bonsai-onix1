using System;
using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.ExceptionServices;

namespace OpenEphys.Onix1
{
    internal static class ObservableExtensions
    {
        public static IObservable<TContext> ConfigureAndLatchController<TContext>(this IObservable<TContext> source, Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            return source.ConfigureContext((context, action, reportError) => context.ConfigureAndLatchController(ctx => action((TContext)ctx), reportError), configure);
        }

        public static IObservable<TContext> ConfigureAndLatchLink<TContext>(this IObservable<TContext> source, Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            return source.ConfigureContext((context, action, reportError) => context.ConfigureAndLatchLink(ctx => action((TContext)ctx), reportError), configure);
        }

        public static IObservable<TContext> ConfigureAndLatchDevice<TContext>(this IObservable<TContext> source, Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            return source.ConfigureContext((context, action, reportError) => context.ConfigureAndLatchDevice(ctx => action((TContext)ctx), reportError), configure);
        }

        public static IObservable<TContext> ConfigureAndLatchDevice<TContext>(this IObservable<TContext> source, Func<TContext, IObserver<TContext>, IDisposable> configure) where TContext : ContextTask
        {
            return Observable.Create<TContext>(observer => source
                .ConfigureAndLatchDevice(context => Configure(context, observer, configure))
                .SubscribeSafe(observer));
        }

        public static IObservable<TContext> ConfigureDirectDevice<TContext>(this IObservable<TContext> source, Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            return source.ConfigureContext((context, action, reportError) => context.ConfigureDirectDevice(ctx => action((TContext)ctx), reportError), configure);
        }

        public static IObservable<TContext> ConfigureDirectDevice<TContext>(this IObservable<TContext> source, Func<TContext, IObserver<TContext>, IDisposable> configure) where TContext : ContextTask
        {
            return Observable.Create<TContext>(observer => source
                .ConfigureDirectDevice(context => Configure(context, observer, configure))
                .SubscribeSafe(observer));
        }

        static readonly TimeSpan MaxPreAcquisitionTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

        // NB: See ContextTask.ConfigurePreAcquisition for when each argument runs and what it may do
        public static IObservable<TContext> ConfigurePreAcquisition<TContext, TResult>(
            this IObservable<TContext> source,
            uint deviceAddress,
            Type deviceType,
            TimeSpan timeout,
            Func<IObservable<oni.Frame>, IObservable<TResult>> data,
            Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            // NB: Checked when the operator is built, rather than when acquisition starts. The maximum is the longest
            // timeout the default Rx scheduler's timers accept.
            if (timeout <= TimeSpan.Zero || timeout > MaxPreAcquisitionTimeout)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
                    $"The pre-acquisition timeout must be greater than zero and at most {MaxPreAcquisitionTimeout}.");
            }

            return source.ConfigureContext(
                (context, action, reportError) => context.ConfigurePreAcquisition(
                    deviceAddress, deviceType, timeout, data, ctx => action((TContext)ctx), reportError),
                configure);
        }

        /// <summary>
        /// Runs a configuration action that reports errors to the operator's observer.
        /// </summary>
        /// <remarks>
        /// An error reported to the observer while the action runs, such as <see
        /// cref="SubscribeSafe{TSource, TResult}"/> failing to apply the current value of a property, fails the
        /// action instead, so that the configuration it made is disposed and the error is reported once the
        /// context has released its locks. Errors reported afterwards, such as failing to apply a property
        /// changed during acquisition, go to the observer.
        /// </remarks>
        static IDisposable Configure<TContext>(
            TContext context,
            IObserver<TContext> observer,
            Func<TContext, IObserver<TContext>, IDisposable> configure)
        {
            // NB: An error can come from another thread while the action runs, such as a property set from the
            // workflow, so checking the flag and storing the error must be atomic with clearing the flag.
            // Otherwise the error can be stored after the action has returned, and never be reported.
            var gate = new object();
            var configuring = true;
            Exception error = null;
            var configurationObserver = Observer.Create<TContext>(
                observer.OnNext,
                ex =>
                {
                    lock (gate)
                    {
                        if (configuring)
                        {
                            error ??= ex;
                            return;
                        }
                    }

                    observer.OnError(ex);
                },
                observer.OnCompleted);

            // NB: Only the configuration the action returns can be disposed, and CompositeDisposable stops at the
            // first member whose disposal throws. So once an action has created its first disposable it must not
            // throw directly: it registers its device first, and reports every later error through the observer,
            // e.g. with SubscribeSafe. A member whose disposal can throw, such as a shutdown that writes to the
            // hardware, must be the last member of its composite.
            IDisposable configuration;
            try { configuration = configure(context, configurationObserver); }
            finally
            {
                lock (gate) configuring = false;
            }

            if (error != null)
            {
                // NB: A failure to dispose, such as a shutdown write that is rejected, most likely has the same
                // cause as the error, which is the one to report
                try { configuration.Dispose(); }
                catch (Exception) { }
                ExceptionDispatchInfo.Capture(error).Throw();
            }

            return configuration;
        }

        static IObservable<TContext> ConfigureContext<TContext>(
            this IObservable<TContext> source,
            Action<TContext, Func<TContext, IDisposable>, Action<Exception>> configureContext,
            Func<TContext, IDisposable> configure) where TContext : ContextTask
        {
            return Observable.Create<TContext>(observer =>
            {
                var contextObserver = Observer.Create<TContext>(
                    context =>
                    {
                        configureContext(context, configure, observer.OnError);
                        observer.OnNext(context);
                    },
                    observer.OnError,
                    observer.OnCompleted);
                return source.SubscribeSafe(contextObserver);
            });
        }

        public static IDisposable SubscribeSafe<TSource, TResult>(
            this IObservable<TSource> source,
            IObserver<TResult> observer,
            Action<TSource> onNext)
        {
            var sourceObserver = Observer.Create<TSource>(
                value =>
                {
                    try { onNext(value); }
                    catch (Exception ex)
                    {
                        observer.OnError(ex);
                    }
                },
                observer.OnError,
                observer.OnCompleted);
            return source.SubscribeSafe(sourceObserver);
        }
    }
}
