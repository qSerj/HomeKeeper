using System.Net;
using System.Net.Http.Headers;
using HomeKeeper.Inbox;
using Xunit;

namespace HomeKeeper.Tests;

public sealed class ReceptionTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory();
    private string Settings => Path.Combine(temporary.FullName, "settings");

    private string CreateWarehouse(string name)
    {
        string path = temporary.CreateSubdirectory(name).FullName;
        Warehouse.Create(path);
        return path;
    }

    [Fact]
    public void KeySurvivesReopeningAndDamagedSettingsArePreserved()
    {
        string root = CreateWarehouse("Первый");
        File.WriteAllText(Settings, "образец");
        Assert.ThrowsAny<IOException>(() => PairingKey.LoadOrCreate(root, Settings));
        Assert.Equal("образец", File.ReadAllText(Settings));
        File.Delete(Settings);
        string key = PairingKey.LoadOrCreate(root, Settings);
        Warehouse.Open(root);
        Assert.True(key == PairingKey.LoadOrCreate(root + Path.DirectorySeparatorChar, Settings));
        string file = Assert.Single(Directory.GetFiles(Settings));
        File.WriteAllText(file, "повреждение");
        Assert.Throws<InvalidDataException>(() => PairingKey.LoadOrCreate(root, Settings));
        Assert.Equal("повреждение", File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(root, "*.key", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ReceiverRejectsForeignKeysAndNeverAcknowledgesUnsavedPackages()
    {
        string first = CreateWarehouse("Первый");
        string second = CreateWarehouse("Второй");
        string original = PairingKey.LoadOrCreate(first, Settings);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var network = new HomeAddress(IPAddress.Loopback, 8, "Тест");
        foreach (string root in new[] { first, first, second })
        {
            Warehouse.Open(root);
            string key = PairingKey.LoadOrCreate(root, Settings);
            string url;
            await using (var server = new PackageReceiver(network, key, 0))
            {
                await server.StartAsync();
                url = server.Address + "/v1/packages";
                await Check(null, 401);
                await Check(original, root == first ? 503 : 401);
                await Check(key, 503);
                await Check(key, 503);
            }
            await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync(url, null));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "входящие")));

            async Task Check(string? token, int status)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                if (token is not null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, (int)response.StatusCode);
                Assert.Equal(status == 401 ? "{\"error\":\"unauthorized\"}" : "{\"error\":\"temporary_failure\"}",
                    await response.Content.ReadAsStringAsync());
            }
        }
    }

    public void Dispose() => temporary.Delete(true);
}
