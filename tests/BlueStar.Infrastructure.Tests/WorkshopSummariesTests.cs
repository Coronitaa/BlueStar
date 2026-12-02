using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Infrastructure.Workshop;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class WorkshopSummariesTests
{
    private sealed class FakeSteam(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Bodies.Add(body);
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };

    [Fact]
    public async Task GetItemSummariesAsync_BatchesIntoOnePost_AndCachesTheTitles()
    {
        var steam = new FakeSteam((_, _) => Json("""
            {"response":{"result":1,"resultcount":3,"publishedfiledetails":[
              {"publishedfileid":"9000001","result":1,"title":"Cool Map","preview_url":"https://img/1.jpg"},
              {"publishedfileid":"9000002","result":1,"title":"No Preview","preview_url":""},
              {"publishedfileid":"9000003","result":9}]}}
            """));
        var service = new WorkshopService(new HttpClient(steam), NullLogger<WorkshopService>.Instance);
        ulong[] ids = [9000001, 9000002, 9000003];

        var first = await service.GetItemSummariesAsync(ids);
        var second = await service.GetItemSummariesAsync(ids);

        steam.Bodies.Should().HaveCount(2); // the unresolved id is asked again, the resolved ones are not
        steam.Bodies[0].Should().Contain("itemcount=3").And.Contain("publishedfileids%5B2%5D=9000003");
        steam.Bodies[1].Should().Contain("itemcount=1");
        first[9000001].Title.Should().Be("Cool Map");
        first[9000001].PreviewUrl.Should().Be("https://img/1.jpg");
        first[9000002].PreviewUrl.Should().BeNull();
        second.Keys.Should().BeEquivalentTo(new ulong[] { 9000001, 9000002 });
    }

    [Fact]
    public async Task GetItemSummariesAsync_ReturnsEmpty_WhenSteamFails()
    {
        var steam = new FakeSteam((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        var service = new WorkshopService(new HttpClient(steam), NullLogger<WorkshopService>.Instance);

        var result = await service.GetItemSummariesAsync([9100001]);

        result.Should().BeEmpty();
    }
}