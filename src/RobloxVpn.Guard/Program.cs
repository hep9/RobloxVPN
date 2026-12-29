using System.ServiceProcess;

namespace RobloxVpn.Guard;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--console", StringComparison.OrdinalIgnoreCase)))
        {
            var service = new GuardService();
            service.RunConsoleAsync().GetAwaiter().GetResult();
            return 0;
        }

        ServiceBase.Run(new GuardService());
        return 0;
    }
}
