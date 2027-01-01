using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace HomeKeeper.Inbox;

internal sealed record HomeAddress(IPAddress Address, int PrefixLength, string Adapter)
{
    public override string ToString() => $"{Address} — {Adapter}";

    public static bool IsPrivate(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public static HomeAddress[] Available() =>
        (from adapter in NetworkInterface.GetAllNetworkInterfaces()
         where adapter.OperationalStatus == OperationalStatus.Up &&
               adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
         from ip in adapter.GetIPProperties().UnicastAddresses
         where ip.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(ip.Address)
         select new HomeAddress(ip.Address, ip.PrefixLength, adapter.Name)).ToArray();
}

internal sealed class PackageReceiver : IAsyncDisposable
{
    public const int Port = 48732;
    private readonly IHost host;
    private bool started;

    public PackageReceiver(HomeAddress network, string key, int port = Port)
    {
        byte[] bytes = network.Address.GetAddressBytes();
        for (int bit = network.PrefixLength; bit < 32; bit++)
            bytes[bit / 8] &= (byte)~(128 >> (bit % 8));
        var subnet = new System.Net.IPNetwork(new IPAddress(bytes), network.PrefixLength);
        byte[] expected = Encoding.ASCII.GetBytes(key);

        host = new HostBuilder().ConfigureWebHost(web => web
            .UseKestrel(options =>
            {
                options.Listen(network.Address, port);
                options.Limits.MaxRequestBodySize = 101L * 1024 * 1024;
            })
            .Configure(app => app.Run(async context =>
            {
                var request = context.Request;
                var response = context.Response;
                response.Headers.Connection = "close";
                if (context.Connection.RemoteIpAddress is not { } remote || !subnet.Contains(remote) ||
                    !HttpMethods.IsPost(request.Method) || request.Path != "/v1/packages")
                {
                    response.StatusCode = 404;
                    return;
                }

                string header = request.Headers.Authorization.ToString();
                if (header.Length != 7 + expected.Length ||
                    !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                    !CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(header[7..])))
                {
                    response.StatusCode = 401;
                    response.Headers.WWWAuthenticate = "Bearer";
                    await response.WriteAsJsonAsync(new { error = "unauthorized" });
                    return;
                }

                // До реализации записи пакета телефон должен сохранить очередь.
                response.StatusCode = 503;
                await response.WriteAsJsonAsync(new { error = "temporary_failure" });
            }))).Build();
    }

    public async Task StartAsync()
    {
        await host.StartAsync();
        started = true;
    }

    internal string Address => host.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (started)
                await host.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        finally
        {
            host.Dispose();
        }
    }
}
