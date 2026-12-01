using System.Net;
using System.Security.Cryptography;
using System.Text;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Services;
using FluentAssertions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

/// <summary>Everything runs against a fake handler, a throwaway key and a temp folder: no network, no real licence.</summary>
public sealed class BluActivationServiceTests : IDisposable
{
    private const long Day = 86400, Now = 1800000000;
    private const string Code = "BLU-0000-0000-0000-0000", OtherCode = "BLU-1111-1111-1111-1111";
    private static readonly byte[] Machine = Encoding.ASCII.GetBytes("test-machine");

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"blu-act-{Guid.NewGuid():N}");
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeHandler _server = new();
    private readonly string _path;
    private byte[]? _machine = Machine;

    public BluActivationServiceTests() => _path = Path.Combine(_root, "ReFix", "blu.lic");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        _key.Dispose();
        _server.Dispose();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? ContentType, string Body)> Requests { get; } = [];
        public Func<string> Reply { get; set; } = () => "{}";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!, request.Content?.Headers.ContentType?.ToString(),
                await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Status) { Content = new StringContent(Reply()) };
        }
    }

    private byte[] PublicKey
    {
        get
        {
            var p = _key.ExportParameters(false);
            return [.. p.Q.X!, .. p.Q.Y!];
        }
    }

    private BluActivationService Service(HttpClient? http = null)
        => new(http ?? new HttpClient(_server, disposeHandler: false), _path,
            () => DateTimeOffset.FromUnixTimeSeconds(Now), () => _machine, PublicKey);

    private BluMembershipInfo Current()
        => new BluMembershipService(_path, () => DateTimeOffset.FromUnixTimeSeconds(Now), () => _machine, PublicKey).GetCurrent();

    private static string Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string Token(long issued = Now, string code = Code, long tokenDays = 7, string? device = null)
    {
        device ??= BluMembershipService.DeviceTag(Machine, code);
        var head = "BLU2." + Url(Encoding.ASCII.GetBytes($"2|{device}|{issued}|{issued + tokenDays * Day}|{issued + 100 * Day}"));
        return head + "." + Url(_key.SignData(Encoding.ASCII.GetBytes(head), HashAlgorithmName.SHA256));
    }

    private static string Grant(string token, int slots = 1) => $"{{\"token\":\"{token}\",\"slots_used\":{slots}}}";

    private static string Licence(string code, string token, long lastSeen = Now - 2 * Day, int slots = 2, int lost = 0)
        => $"{code}\n{token}\n{lastSeen}\n{slots}\n{lost}\n";

    private void Save(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, content);
    }

    private void OnlyTheLicenceExists()
        => Directory.GetFiles(Path.GetDirectoryName(_path)!).Should().Equal(_path);

    // ---- Activation ----

    [Fact]
    public async Task Activate_ValidReply_PostsReFixBodyAndWritesFiveLines()
    {
        var token = Token();
        _server.Reply = () => Grant(token, slots: 2);

        var result = await Service().ActivateAsync(" blu-oooo 0000-0000-0000 \n");

        result.Should().Be(BluActivationResult.Success);
        var request = _server.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.Should().Be(new Uri("https://refix-blu.blufix.workers.dev/activate"));
        request.ContentType.Should().Be("application/json");
        request.Body.Should().Be($"{{\"code\":\"{Code}\",\"device\":\"{BluMembershipService.DeviceTag(Machine, Code)}\"}}");
        File.ReadAllBytes(_path).Should().Equal(Encoding.ASCII.GetBytes($"{Code}\n{token}\n{Now}\n2\n0\n"));
        OnlyTheLicenceExists();
        Current().IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Activate_ReplacesAnotherLicence()
    {
        Save(Licence(OtherCode, Token(code: OtherCode), lost: 1));
        var token = Token();
        _server.Reply = () => Grant(token);

        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.Success);

        File.ReadAllText(_path).Should().Be($"{Code}\n{token}\n{Now}\n1\n0\n");
        OnlyTheLicenceExists();
    }

    [Theory]
    [InlineData("")]
    [InlineData("BLU-1234")]
    [InlineData("BLU-0000-0000-0000-000\"")]
    public async Task Activate_NotACode_SendsNothing(string typed)
    {
        (await Service().ActivateAsync(typed)).Should().Be(BluActivationResult.BadCode);

        _server.Requests.Should().BeEmpty();
        File.Exists(_path).Should().BeFalse();
    }

    [Theory]
    [InlineData("{\"error\":\"unknown\"}", BluActivationResult.UnknownCode)]
    [InlineData("{\"error\":\"slot_lost\"}", BluActivationResult.SlotLost)]
    [InlineData("{\"error\":\"expired\"}", BluActivationResult.Expired)]
    [InlineData("{\"error\":\"revoked\"}", BluActivationResult.Revoked)]
    [InlineData("{\"error\":\"boom\"}", BluActivationResult.ServerError)]
    [InlineData("{\"token\":5}", BluActivationResult.ServerError)]
    [InlineData("{\"token\":\"BLU2.abc.def\"}", BluActivationResult.ServerError)]
    [InlineData("[]", BluActivationResult.ServerError)]
    [InlineData("<html>", BluActivationResult.ServerError)]
    [InlineData("", BluActivationResult.ServerError)]
    public async Task Activate_Failure_LeavesTheLicenceUntouched(string reply, BluActivationResult expected)
    {
        var before = Licence(OtherCode, "old-token");
        Save(before);
        _server.Reply = () => reply;
        _server.Status = HttpStatusCode.BadRequest; // ReFix reads the body whatever the status

        (await Service().ActivateAsync(Code)).Should().Be(expected);

        File.ReadAllText(_path).Should().Be(before);
        OnlyTheLicenceExists();
    }

    [Fact]
    public async Task Activate_TokenForAnotherPcOrSignedByAnotherKey_IsNotWritten()
    {
        var foreign = Token(device: new string('b', 64));
        _server.Reply = () => Grant(foreign);
        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.ServerError);

        var tampered = Token()[..^6] + "AAAAAA";
        _server.Reply = () => Grant(tampered);
        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.ServerError);

        File.Exists(_path).Should().BeFalse();
    }

    [Theory]
    [InlineData(-30)] // PC clock behind the server
    [InlineData(30)]  // PC clock past the token's end
    public async Task Activate_WithTheClockOff_ReportsTheClockAndWritesNothing(int days)
    {
        var token = Token();
        _server.Reply = () => Grant(token);
        var p = _key.ExportParameters(false);
        var payload = System.Buffers.Text.Base64Url.DecodeFromChars(token.Split('.')[1]);
        var issued = long.Parse(Encoding.ASCII.GetString(payload).Split('|')[2]);
        var service = new BluActivationService(new HttpClient(_server), _path,
            () => DateTimeOffset.FromUnixTimeSeconds(issued).AddDays(days), () => Machine, [.. p.Q.X!, .. p.Q.Y!]);

        (await service.ActivateAsync(Code)).Should().Be(BluActivationResult.ClockWrong);

        File.Exists(_path).Should().BeFalse();
    }

    [Theory]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(TaskCanceledException))] // HttpClient's timeout
    public async Task Activate_Offline_ChangesNothing(Type failure)
    {
        _server.Reply = () => throw (Exception)Activator.CreateInstance(failure)!;

        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.Offline);

        File.Exists(_path).Should().BeFalse();
    }

    [Fact]
    public async Task Activate_OversizedReply_IsRejected()
    {
        var token = Token();
        _server.Reply = () => Grant(token) + new string(' ', 5000);
        var http = new HttpClient(_server, disposeHandler: false);

        (await Service(http).ActivateAsync(Code)).Should().Be(BluActivationResult.Offline);

        http.MaxResponseContentBufferSize.Should().Be(4096);
        http.Timeout.Should().Be(TimeSpan.FromSeconds(15));
        File.Exists(_path).Should().BeFalse();
    }

    [Fact]
    public async Task Activate_NoMachineIdentifier_SendsNothing()
    {
        _machine = null;

        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.ServerError);

        _server.Requests.Should().BeEmpty();
    }

    [Fact]
    [Trait("OS", "Windows")] // share locks are only enforced there
    public async Task Activate_FileHeldOpen_ReportsSaveFailedAndKeepsIt()
    {
        var before = Licence(OtherCode, "old-token");
        Save(before);
        var token = Token();
        _server.Reply = () => Grant(token);

        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read)) // like ReFix's streams: no delete sharing
            (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.SaveFailed);

        File.ReadAllText(_path).Should().Be(before);
        OnlyTheLicenceExists();
    }

    [Fact]
    [Trait("OS", "Windows")]
    public async Task Activate_FileBrieflyHeldOpen_Retries()
    {
        Save(Licence(OtherCode, "old-token"));
        var token = Token();
        _server.Reply = () => Grant(token);
        var held = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(150).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);

        (await Service().ActivateAsync(Code)).Should().Be(BluActivationResult.Success);

        await release;
        File.ReadAllText(_path).Should().StartWith(Code + "\n");
    }

    // ---- Renewal ----

    [Fact]
    public async Task Renew_NoLicence_SendsNothingAndCreatesNothing()
    {
        await Service().RenewIfDueAsync();

        _server.Requests.Should().BeEmpty();
        Directory.Exists(_root).Should().BeFalse();
    }

    [Theory]
    [InlineData(2, 7)]  // active, older than a day
    [InlineData(30, 7)] // token over, membership not
    public async Task Renew_OldOrExpiredToken_SendsRefreshAndSaves(int ageDays, int tokenDays)
    {
        Save(Licence(Code, Token(Now - ageDays * Day, tokenDays: tokenDays), lost: 1));
        var fresh = Token();
        _server.Reply = () => Grant(fresh);

        await Service().RenewIfDueAsync();

        _server.Requests.Should().ContainSingle().Which.Body.Should()
            .Be($"{{\"code\":\"{Code}\",\"device\":\"{BluMembershipService.DeviceTag(Machine, Code)}\",\"refresh\":true}}");
        File.ReadAllText(_path).Should().Be($"{Code}\n{fresh}\n{Now}\n1\n0\n");
        OnlyTheLicenceExists();
    }

    [Fact]
    public async Task Renew_TokenYoungerThanADay_SendsNothing()
    {
        Save(Licence(Code, Token(Now - Day + 60)));

        await Service().RenewIfDueAsync();

        _server.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Renew_UnusableLicence_SendsNothing()
    {
        string[] unusable =
        [
            "", Code + "\n", "garbage\ngarbage\n",
            Licence(Code, "BLU2.abc.def"),
            Licence(Code, Token(Now - 2 * Day, device: new string('b', 64))), // another PC
            Licence(Code, Token(Now - 2 * Day), lastSeen: Now + 50 * Day),    // clock wrong
        ];

        foreach (var content in unusable)
        {
            Save(content);
            await Service().RenewIfDueAsync();
            File.ReadAllText(_path).Should().Be(content);
        }

        _server.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Renew_SlotLost_OnlyMarksTheFifthLine()
    {
        var old = Token(Now - 2 * Day);
        Save(Licence(Code, old, lastSeen: 1799900000, slots: 2));
        _server.Reply = () => "{\"error\":\"slot_lost\"}";

        await Service().RenewIfDueAsync();

        File.ReadAllText(_path).Should().Be($"{Code}\n{old}\n1799900000\n2\n1\n");
        OnlyTheLicenceExists();
        Current().Should().Match<BluMembershipInfo>(i => i.SlotLost && i.IsActive);
    }

    [Fact]
    public async Task Renew_Revoked_DeletesLicence()
    {
        Save(Licence(Code, Token(Now - 2 * Day)));
        _server.Reply = () => "{\"error\":\"revoked\"}";

        await Service().RenewIfDueAsync();

        _server.Requests.Should().HaveCount(1);
        File.Exists(_path).Should().BeFalse();
        Current().IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyWithServer_FreshTokenRevoked_DeletesLicenceBefore24Hours()
    {
        Save(Licence(Code, Token(Now - 60))); // activated 1 minute ago
        _server.Reply = () => "{\"error\":\"revoked\"}";

        var result = await Service().VerifyWithServerAsync();

        result.Should().Be(BluActivationResult.Revoked);
        _server.Requests.Should().HaveCount(1);
        File.Exists(_path).Should().BeFalse();
        Current().IsActive.Should().BeFalse();
    }

    [Theory]
    [InlineData("{\"error\":\"unknown\"}")]
    [InlineData("{\"error\":\"expired\"}")]
    [InlineData("{\"token\":\"BLU2.abc.def\"}")]
    [InlineData("not json")]
    public async Task Renew_OtherErrors_ChangeAndDeleteNothing(string reply)
    {
        var before = Licence(Code, Token(Now - 2 * Day));
        Save(before);
        _server.Reply = () => reply;

        await Service().RenewIfDueAsync();

        _server.Requests.Should().HaveCount(1);
        File.ReadAllText(_path).Should().Be(before);
    }

    [Fact]
    public async Task Renew_Offline_ChangesNothingAndDoesNotThrow()
    {
        var before = Licence(Code, Token(Now - 2 * Day));
        Save(before);
        _server.Reply = () => throw new HttpRequestException();

        await Service().RenewIfDueAsync();

        File.ReadAllText(_path).Should().Be(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renew_LicenceRewrittenMeanwhile_IsNotOverwritten(bool slotLost)
    {
        var old = Token(Now - 2 * Day);
        string[] concurrent =
        [
            Licence(Code, Token(Now - 60)),                    // ReFix renewed first
            Licence(OtherCode, Token(code: OtherCode)),        // another code was activated
            Licence(OtherCode, old),
            "",                                                // ReFix halfway through its rewrite
        ];

        foreach (var content in concurrent)
        {
            Save(Licence(Code, old));
            var fresh = Token();
            _server.Reply = () =>
            {
                Save(content);
                return slotLost ? "{\"error\":\"slot_lost\"}" : Grant(fresh);
            };

            await Service().RenewIfDueAsync();

            File.ReadAllText(_path).Should().Be(content);
        }
    }

    [Fact]
    public async Task Renew_LicenceRemovedMeanwhile_IsNotRecreated()
    {
        Save(Licence(Code, Token(Now - 2 * Day)));
        var fresh = Token();
        _server.Reply = () =>
        {
            File.Delete(_path);
            return Grant(fresh);
        };

        await Service().RenewIfDueAsync();

        File.Exists(_path).Should().BeFalse();
    }

    [Fact]
    public async Task Renew_OnlyLastSeenChangedMeanwhile_StillSaves()
    {
        var old = Token(Now - 2 * Day);
        Save(Licence(Code, old));
        var fresh = Token();
        _server.Reply = () =>
        {
            Save(Licence(Code, old, lastSeen: Now - 5)); // ReFix's hourly watermark
            return Grant(fresh);
        };

        await Service().RenewIfDueAsync();

        File.ReadAllText(_path).Should().Be($"{Code}\n{fresh}\n{Now}\n1\n0\n");
    }
}
