using Avalonia;

namespace HomeKeeper;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var instanceMutex = new Mutex(false, @"Local\HomeKeeper.Desktop");

        try
        {
            if (!instanceMutex.WaitOne(0))
                return 0;
        }
        catch (AbandonedMutexException)
        {
            // После аварийного завершения предыдущего процесса мьютекс уже получен.
        }

        try
        {
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            instanceMutex.ReleaseMutex();
        }
    }
}
