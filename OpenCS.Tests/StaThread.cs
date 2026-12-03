using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;

namespace OpenCS.Tests;

/// <summary>
/// Поток STA для тестов окон и VM без <c>new Application()</c>. После тела диспетчер потока (если тело его создало)
/// останавливается <see cref="Dispatcher.InvokeShutdown"/>: брошенный работающим диспетчер окна примерно в каждом
/// 2–3-м полном прогоне убивал testhost с кодом −1 без стека и дампа (найдено 03.12 на окнах мастера).
/// </summary>
public static class StaThread
{
    /// <summary>Выполняет <paramref name="body"/> в новом потоке STA и ждёт его; исключение тела — в вызывающий поток.</summary>
    public static void Run(Action body)
    {
        Exception? error = null;
        var thread = New(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
        });
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Выполняет <paramref name="body"/> в потоке STA и возвращает его результат.</summary>
    public static T Run<T>(Func<T> body)
    {
        T result = default!;
        Run(() => { result = body(); });
        return result;
    }

    static readonly Lazy<Dispatcher> AppDispatcher = new(() =>
    {
        Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            d = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "OpenCS.Tests WPF Application" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
        return d!;
    });

    /// <summary>
    /// Выполняет <paramref name="body"/> в единственном на процесс потоке STA с <see cref="System.Windows.Application"/>
    /// (для вида, которому нужны ресурсы приложения). Поток живёт до конца процесса: глобальный Application,
    /// созданный в потоке теста, после выхода потока оставался с мёртвым диспетчером — полный прогон OpenCS.Tests
    /// обрывался «Сбой хост-процесса» (код −1), без двух таких тестов доходил до конца (03.12).
    /// Окна, открытые телом, тело и закрывает; исключение тела — в вызывающий поток.
    /// </summary>
    public static void RunWithApp(Action<System.Windows.Application> body)
    {
        Exception? error = null;
        AppDispatcher.Value.Invoke(() =>
        {
            try { body(System.Windows.Application.Current); }
            catch (Exception ex) { error = ex; }
        });
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>
    /// Поток STA (не запущен), который после <paramref name="body"/> — и при исключении — останавливает свой диспетчер.
    /// Для тестов со своим разбором исключений и <c>Join</c>.
    /// </summary>
    public static Thread New(Action body)
    {
        var thread = new Thread(() =>
        {
            try { body(); }
            finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        return thread;
    }
}
