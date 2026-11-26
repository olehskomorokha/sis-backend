using System.Text;
using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using SmartInfluence.Services.Models;
using SmartInfluence.Services.Services;

namespace SmartInfluence.Services.Tests;

public class ElasticsearchServiceTests
{
    [Fact]
    public async Task GetAllBloggerTags_MixedChannelAndVideoTags_ReturnsDistinctUkrainianTags()
    {
        var (service, requests) = CreateService("""
            {
                "hits": { "hits": [] },
                "aggregations": {
                    "sterms#unique_channel_tags": {
                        "buckets": [
                            { "key": "  Київ, English, , українська  ", "doc_count": 2 },
                            { "key": "   ", "doc_count": 1 },
                            { "key": "руский", "doc_count": 1 }
                        ]
                    },
                    "sterms#unique_video_tags": {
                        "buckets": [
                            { "key": "КИЇВ, Ґаджети, Європа", "doc_count": 2 },
                            { "key": "УКРАЇНСЬКА, місто", "doc_count": 1 }
                        ]
                    }
                }
            }
            """);

        var tags = await service.GetAllBloggerTags();

        Assert.Equal(new[] { "Київ", "українська", "Ґаджети", "Європа", "місто" }, tags);
        using var request = ReadSearchRequest(requests);
        Assert.Equal(0, request.RootElement.GetProperty("size").GetInt32());
        var aggregations = request.RootElement.GetProperty("aggregations");
        AssertTermsAggregation(aggregations, "unique_channel_tags", "interests.channelTags.keyword");
        AssertTermsAggregation(aggregations, "unique_video_tags", "interests.videoTags.keyword");
    }

    [Theory]
    [InlineData("""{ "hits": { "hits": [] } }""")]
    [InlineData("""{ "hits": { "hits": [] }, "aggregations": { "sterms#unique_video_tags": { "buckets": [] } } }""")]
    public async Task GetAllBloggerTags_NoAggregationBuckets_ReturnsEmptyList(string response)
    {
        var (service, _) = CreateService(response);

        var tags = await service.GetAllBloggerTags();

        Assert.Empty(tags);
    }

    [Fact]
    public async Task RecommendBloggersAsync_TagsFiltersAndMixedHits_QueriesAndRanksMappedChannels()
    {
        var (service, requests) = CreateService("""
            {
                "hits": {
                    "hits": [
                        { "_id": "missing-source", "_score": 100 },
                        {
                            "_id": "brand-match", "_score": 8,
                            "_source": {
                                "channelId": "brand-match", "name": "Brand match",
                                "channelUrl": "https://example.test/brand-match"
                            }
                        },
                        {
                            "_id": "engaged", "_score": 2,
                            "_source": {
                                "channelId": "engaged", "name": "Engaged creator",
                                "channelUrl": "https://example.test/engaged", "countryCode": "UA",
                                "language": "uk", "description": "Technology reviews",
                                "avatarUrl": "https://example.test/engaged.png",
                                "fields": { "subscriberCount": 1200 },
                                "statictics": {
                                    "engagementRate": 10,
                                    "perHalfYear": {
                                        "videoCount": 12, "postPerDay": 0.5, "avgLike": 80,
                                        "avgView": 1500, "avgComment": 20
                                    }
                                }
                            }
                        }
                    ]
                }
            }
            """);
        var criteria = new ProductCriteriaModel
        {
            ChannelTags = [" tech ", "TECH", "  "],
            VideoTags = [" reviews ", "REVIEWS", ""]
        };
        var filters = new InfluencerRecommendationFiltersModel
        {
            Tags = [" Tech ", " gadgets ", " "],
            Country = "UA",
            MinFollowersCount = 1000,
            MinAvgViews = 500
        };

        var results = await service.RecommendBloggersAsync(criteria, filters);

        Assert.Collection(results,
            engaged =>
            {
                Assert.Equal("engaged", engaged.ChannelId);
                Assert.Equal("Engaged creator", engaged.ChannelName);
                Assert.Equal("https://example.test/engaged", engaged.ChannelUrl);
                Assert.Equal("UA", engaged.CountryCode);
                Assert.Equal("uk", engaged.Language);
                Assert.Equal("Technology reviews", engaged.Description);
                Assert.Equal("https://example.test/engaged.png", engaged.AvatarUrl);
                Assert.Equal(1200, engaged.FollowersCount);
                Assert.Equal(10f, engaged.EngagementRate);
                Assert.Equal(12, engaged.VideoCount);
                Assert.Equal(0.5f, engaged.PostPerDay);
                Assert.Equal(80, engaged.AvgLike);
                Assert.Equal(1500, engaged.AvgView);
                Assert.Equal(20, engaged.AvgComment);
                Assert.Equal(2d, engaged.Score);
                Assert.Equal(0m, engaged.BrandFitScore);
                Assert.Equal(100m, engaged.EngagementScore);
                Assert.Equal(50m, engaged.PostFrequencyScore);
                Assert.Equal(150m, engaged.PredictedEngagement);
                Assert.Equal(58, engaged.TotalScore);
            },
            brandMatch =>
            {
                Assert.Equal("brand-match", brandMatch.ChannelId);
                Assert.Equal(8d, brandMatch.Score);
                Assert.Equal(100m, brandMatch.BrandFitScore);
                Assert.Equal(32, brandMatch.TotalScore);
                Assert.Equal(0, brandMatch.FollowersCount);
                Assert.Empty(brandMatch.CountryCode);
            });

        using var request = ReadSearchRequest(requests);
        Assert.Equal(100, request.RootElement.GetProperty("size").GetInt32());
        var query = request.RootElement.GetProperty("query").GetProperty("bool");
        var filterClauses = ReadClauses(query.GetProperty("filter"));
        Assert.Equal(4, filterClauses.Length);
        var countryFilter = Assert.Single(filterClauses, clause => clause.TryGetProperty("term", out _));
        var country = countryFilter.GetProperty("term").GetProperty("countryCode.keyword");
        Assert.Equal("UA", country.GetProperty("value").GetString());
        Assert.True(country.GetProperty("case_insensitive").GetBoolean());
        var ranges = filterClauses.Where(clause => clause.TryGetProperty("range", out _))
            .Select(ReadMinimum).ToDictionary(range => range.Field, range => range.Minimum);
        Assert.Equal(1000, ranges["fields.subscriberCount"]);
        Assert.Equal(500, ranges["statictics.perHalfYear.avgView"]);
        Assert.Equal(4, ranges["statictics.perHalfYear.videoCount"]);
        Assert.Equal("1", query.GetProperty("minimum_should_match").ToString());
        (string Field, string? Value, float Boost, bool CaseInsensitive)[] expectedWildcards =
        [
            ("interests.channelTags", "*tech*", 4, true),
            ("name", "*tech*", 2, true),
            ("description", "*tech*", 1.5f, true),
            ("interests.channelTags", "*gadgets*", 4, true),
            ("name", "*gadgets*", 2, true),
            ("description", "*gadgets*", 1.5f, true),
            ("interests.videoTags", "*reviews*", 3, true),
            ("interests.videoTitle", "*reviews*", 2, true)
        ];
        var wildcards = ReadClauses(query.GetProperty("should")).Select(ReadWildcard);
        Assert.Equal(expectedWildcards.Order(), wildcards.Order());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    [InlineData(25, 20)]
    public async Task RecommendBloggersAsync_ResultCountRequested_ReturnsTopChannelsWithinLimits(
        int requestedCount, int expectedCount)
    {
        var hits = Enumerable.Range(1, 25).Select(score => new
        {
            _score = score,
            _source = new
            {
                channelId = $"channel-{score}",
                name = $"Channel {score}",
                channelUrl = $"https://example.test/channel-{score}"
            }
        });
        var response = JsonSerializer.Serialize(new { hits = new { hits } });
        var (service, requests) = CreateService(response);
        var filters = new InfluencerRecommendationFiltersModel { ResultCount = requestedCount, Country = "  " };

        var results = await service.RecommendBloggersAsync(new ProductCriteriaModel(), filters);

        Assert.Equal(Enumerable.Range(26 - expectedCount, expectedCount).Reverse()
            .Select(score => $"channel-{score}"), results.Select(channel => channel.ChannelId));
        using var request = ReadSearchRequest(requests);
        var query = request.RootElement.GetProperty("query").GetProperty("bool");
        var filter = Assert.Single(ReadClauses(query.GetProperty("filter")));
        Assert.Equal(("statictics.perHalfYear.videoCount", 4), ReadMinimum(filter));
        Assert.False(query.TryGetProperty("should", out _));
        Assert.False(query.TryGetProperty("minimum_should_match", out _));
    }

    [Theory]
    [InlineData(200, """{ "hits": { "hits": [] } }""")]
    [InlineData(400, """{ "error": { "type": "search_phase_execution_exception", "reason": "Search failed" }, "status": 400 }""")]
    public async Task RecommendBloggersAsync_NoHitsOrFailedSearch_ReturnsEmptyList(int statusCode, string response)
    {
        var (service, _) = CreateService(response, statusCode);

        var results = await service.RecommendBloggersAsync(new ProductCriteriaModel(), new InfluencerRecommendationFiltersModel());

        Assert.Empty(results);
    }

    [Fact]
    public async Task GetById_ChannelFound_QueriesExactIdAndReturnsDocument()
    {
        var (service, requests) = CreateService("""
            {
                "hits": {
                    "hits": [
                        {
                            "_id": "elastic-document-id",
                            "_source": {
                                "channelId": "UC-kP_123", "name": "Test channel",
                                "channelUrl": "https://example.test/UC-kP_123",
                                "fields": { "subscriberCount": 700 }
                            }
                        }
                    ]
                }
            }
            """);

        var result = await service.GetById("UC-kP_123");

        Assert.NotNull(result);
        Assert.Equal("UC-kP_123", result.ChannelId);
        Assert.Equal("Test channel", result.Name);
        Assert.Equal("https://example.test/UC-kP_123", result.ChannelUrl);
        Assert.Equal(700, result.Fields.SubscriberCount);
        using var request = ReadSearchRequest(requests);
        Assert.Equal(1, request.RootElement.GetProperty("size").GetInt32());
        var term = request.RootElement.GetProperty("query").GetProperty("term").GetProperty("channelId.keyword");
        Assert.Equal("UC-kP_123", term.GetProperty("value").GetString());
    }

    [Fact]
    public async Task GetById_ChannelMissing_ReturnsNull()
    {
        var (service, _) = CreateService("""{ "hits": { "hits": [] } }""");

        var result = await service.GetById("missing-channel");

        Assert.Null(result);
    }

    private static (ElasticsearchService Service, List<ApiCallDetails> Requests) CreateService(
        string response, int statusCode = 200)
    {
        var requests = new List<ApiCallDetails>();
        var headers = new Dictionary<string, IEnumerable<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["x-elastic-product"] = ["Elasticsearch"]
        };
        var invoker = new InMemoryRequestInvoker(Encoding.UTF8.GetBytes(response), statusCode, null,
            "application/json", headers);
        var settings = new ElasticsearchClientSettings(invoker)
            .DisableDirectStreaming()
            .OnRequestCompleted(requests.Add);

        return (new ElasticsearchService(new ElasticsearchClient(settings)), requests);
    }

    private static JsonDocument ReadSearchRequest(List<ApiCallDetails> requests)
    {
        var request = Assert.Single(requests);
        Assert.Equal("/youtube/_search", request.Uri!.AbsolutePath);
        Assert.NotNull(request.RequestBodyInBytes);
        return JsonDocument.Parse(request.RequestBodyInBytes);
    }

    private static void AssertTermsAggregation(JsonElement aggregations, string name, string field)
    {
        var terms = aggregations.GetProperty(name).GetProperty("terms");
        Assert.Equal(field, terms.GetProperty("field").GetString());
        Assert.Equal(1000, terms.GetProperty("size").GetInt32());
    }

    private static JsonElement[] ReadClauses(JsonElement clauses)
    {
        return clauses.ValueKind == JsonValueKind.Array ? clauses.EnumerateArray().ToArray() : [clauses];
    }

    private static (string Field, int Minimum) ReadMinimum(JsonElement clause)
    {
        var range = Assert.Single(clause.GetProperty("range").EnumerateObject());
        return (range.Name, range.Value.GetProperty("gte").GetInt32());
    }

    private static (string Field, string? Value, float Boost, bool CaseInsensitive) ReadWildcard(JsonElement clause)
    {
        var wildcard = Assert.Single(clause.GetProperty("wildcard").EnumerateObject());
        return (wildcard.Name, wildcard.Value.GetProperty("value").GetString(),
            wildcard.Value.GetProperty("boost").GetSingle(),
            wildcard.Value.GetProperty("case_insensitive").GetBoolean());
    }
}
