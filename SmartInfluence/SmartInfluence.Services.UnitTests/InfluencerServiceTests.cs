using Moq;
using SmartInfluence.Data.Entities;
using SmartInfluence.Data.Interfaces;
using SmartInfluence.Services.Interfaces;
using SmartInfluence.Services.Models;
using SmartInfluence.Services.Services;

namespace SmartInfluence.Services.Tests;

public class InfluencerServiceTests
{
    private const int ClientId = 42;
    private const int InfluencerId = 10;
    private const string ChannelId = "channel-10";
    private static readonly DateTime CalculatedAt = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IInfluencerRepository> _influencers = new(MockBehavior.Strict);
    private readonly Mock<IProductQueryAiService> _productAi = new(MockBehavior.Strict);
    private readonly Mock<IElasticsearchService> _search = new(MockBehavior.Strict);
    private readonly InfluencerService _service;

    public InfluencerServiceTests()
    {
        _service = new InfluencerService(_influencers.Object, _productAi.Object, _search.Object);
    }

    [Fact]
    public async Task GetAllAsync_InfluencersExist_ReturnsAllMappedProfiles()
    {
        var first = CreateInfluencer();
        var second = CreateInfluencer(20);
        _influencers.Setup(repository => repository.GetAllAsync()).ReturnsAsync([first, second]);

        var results = await _service.GetAllAsync();

        Assert.Collection(results,
            profile =>
            {
                AssertProfile(profile, first);
                Assert.Null(profile.Score);
            },
            profile =>
            {
                AssertProfile(profile, second);
                Assert.Null(profile.Score);
            });
    }

    [Fact]
    public async Task GetAllAsync_NoInfluencers_ReturnsEmptyList()
    {
        _influencers.Setup(repository => repository.GetAllAsync()).ReturnsAsync([]);

        var results = await _service.GetAllAsync();

        Assert.Empty(results);
    }

    [Fact]
    public async Task GetByIdAsync_InfluencerExists_ReturnsMappedProfile()
    {
        var influencer = CreateInfluencer();
        _influencers.Setup(repository => repository.GetByIdAsync(InfluencerId)).ReturnsAsync(influencer);

        var result = await _service.GetByIdAsync(InfluencerId);

        Assert.NotNull(result);
        AssertProfile(result, influencer);
        Assert.Null(result.Score);
    }

    [Fact]
    public async Task GetByIdAsync_InfluencerIsMissing_ReturnsNull()
    {
        _influencers.Setup(repository => repository.GetByIdAsync(InfluencerId)).ReturnsAsync((Influencers?)null);

        var result = await _service.GetByIdAsync(InfluencerId);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetByClientIdAsync_ScoresAreUnorderedAndSomeAreMissing_MatchesScoresByInfluencerId()
    {
        var scored = CreateInfluencer(InfluencerId);
        var unscored = CreateInfluencer(20);
        var anotherScored = CreateInfluencer(30);
        _influencers.Setup(repository => repository.GetByClientIdAsync(ClientId))
            .ReturnsAsync([scored, unscored, anotherScored]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
                It.Is<IEnumerable<int>>(ids => ids.Order().SequenceEqual(new[] { InfluencerId, 20, 30 }))))
            .ReturnsAsync([
                new InfluencerScore { InfluencerId = 30, EngagementRate = 5.5m },
                new InfluencerScore { InfluencerId = InfluencerId, EngagementRate = 3.25m, CalculatedAt = CalculatedAt }
            ]);

        var results = await _service.GetByClientIdAsync(ClientId);

        Assert.Collection(results,
            profile =>
            {
                AssertProfile(profile, scored);
                var score = Assert.IsType<InfluencerScoreModel>(profile.Score);
                Assert.Equal(3.25f, score.EngagementRate);
                Assert.Equal(CalculatedAt, score.CalculatedAt);
            },
            profile =>
            {
                AssertProfile(profile, unscored);
                Assert.Null(profile.Score);
            },
            profile =>
            {
                AssertProfile(profile, anotherScored);
                Assert.Equal(5.5f, Assert.IsType<InfluencerScoreModel>(profile.Score).EngagementRate);
            });
    }

    [Fact]
    public async Task GetByClientIdAsync_ClientHasNoInfluencers_ReturnsEmptyList()
    {
        _influencers.Setup(repository => repository.GetByClientIdAsync(ClientId)).ReturnsAsync([]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
            It.Is<IEnumerable<int>>(ids => !ids.Any()))).ReturnsAsync([]);

        var results = await _service.GetByClientIdAsync(ClientId);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SaveRecommendedAsync_ModelIsNull_RejectsInputBeforeRepositoryAccess()
    {
        var exception = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            _service.SaveRecommendedAsync(null!, ClientId));

        Assert.Equal("model", exception.ParamName);
        _influencers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, "Channel 10", nameof(RecommendedChannelModel.ChannelId))]
    [InlineData("", "Channel 10", nameof(RecommendedChannelModel.ChannelId))]
    [InlineData(" \t ", "Channel 10", nameof(RecommendedChannelModel.ChannelId))]
    [InlineData(ChannelId, null, nameof(RecommendedChannelModel.ChannelName))]
    [InlineData(ChannelId, "", nameof(RecommendedChannelModel.ChannelName))]
    [InlineData(ChannelId, " \t ", nameof(RecommendedChannelModel.ChannelName))]
    public async Task SaveRecommendedAsync_ChannelIdentityIsBlank_RejectsInputBeforeRepositoryAccess(
        string? channelId, string? channelName, string missingProperty)
    {
        var model = new RecommendedChannelModel { ChannelId = channelId, ChannelName = channelName! };

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.SaveRecommendedAsync(model, ClientId));

        Assert.Equal("model", exception.ParamName);
        Assert.Contains(missingProperty, exception.Message);
        _influencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SaveRecommendedAsync_ChannelIsNew_PersistsProfileScoreAndClientLinkWithAssignedId()
    {
        var model = CreateRecommendation();
        var sequence = new MockSequence();
        _influencers.InSequence(sequence).Setup(repository => repository.GetByInfluencerIdAsync(ChannelId))
            .ReturnsAsync((Influencers?)null);
        _influencers.InSequence(sequence).Setup(repository => repository.CreateAsync(It.Is<Influencers>(profile =>
                profile.InfluencerId == ChannelId &&
                profile.Platform == "YouTube" &&
                profile.ChannelName == "Channel 10" &&
                profile.ChannelUrl == "https://example.test/channels/10" &&
                profile.AvatarUrl == "https://example.test/avatars/10.png" &&
                profile.Description == "A channel about bikes." &&
                profile.Country == "UA" &&
                profile.Lenguage == "uk" &&
                profile.FollowersCount == 1050)))
            .Callback<Influencers>(profile => profile.Id = InfluencerId)
            .Returns(Task.CompletedTask);
        _influencers.InSequence(sequence).Setup(repository => repository.AddScoreAsync(It.Is<InfluencerScore>(score =>
                score.InfluencerId == InfluencerId &&
                score.EngagementRate == 3.25m &&
                score.PostsCount == 8 &&
                score.AvgViews == 1200m &&
                score.AvgLikes == 42m &&
                score.AvgComments == 5m)))
            .Returns(Task.CompletedTask);
        _influencers.InSequence(sequence)
            .Setup(repository => repository.ClientInfluencerExistsAsync(ClientId, InfluencerId)).ReturnsAsync(false);
        _influencers.InSequence(sequence).Setup(repository => repository.AddClientInfluencerAsync(
                It.Is<ClientInfluencer>(link => link.ClientId == ClientId &&
                    link.InfluencerId == InfluencerId &&
                    link.TotalScore == 81 &&
                    link.BrandFitScore == 64.5m &&
                    link.PredictedEngagement == 39m &&
                    link.AiReview == "Relevant channel" &&
                    link.Status == Status.Active)))
            .Returns(Task.CompletedTask);

        var before = DateTime.UtcNow;
        var result = await _service.SaveRecommendedAsync(model, ClientId);
        var after = DateTime.UtcNow;

        AssertProfile(result, CreateInfluencer());
        var score = Assert.IsType<InfluencerScoreModel>(result.Score);
        Assert.Equal(3.25f, score.EngagementRate);
        Assert.Equal(8, score.PostCount);
        Assert.Equal(1200m, score.AvgViews);
        Assert.Equal(42m, score.AvgLikes);
        Assert.Equal(5m, score.AvgComments);
        Assert.InRange(score.CalculatedAt, before, after);
        _influencers.Verify(repository => repository.AddClientInfluencerAsync(It.IsAny<ClientInfluencer>()), Times.Once);
    }

    [Fact]
    public async Task SaveRecommendedAsync_ExistingChannelIsUnlinked_AddsLinkAndReturnsStoredScore()
    {
        var model = CreateRecommendation();
        model.ChannelName = "Name from search";
        model.AiReview = null;
        var stored = CreateInfluencer();
        var score = new InfluencerScore { InfluencerId = InfluencerId, EngagementRate = 7.5m, CalculatedAt = CalculatedAt };
        SetupExistingChannel(stored, score);
        _influencers.Setup(repository => repository.ClientInfluencerExistsAsync(ClientId, InfluencerId)).ReturnsAsync(false);
        _influencers.Setup(repository => repository.AddClientInfluencerAsync(It.IsAny<ClientInfluencer>()))
            .Returns(Task.CompletedTask);

        var result = await _service.SaveRecommendedAsync(model, ClientId);

        AssertProfile(result, stored);
        var returnedScore = Assert.IsType<InfluencerScoreModel>(result.Score);
        Assert.Equal(7.5f, returnedScore.EngagementRate);
        Assert.Equal(CalculatedAt, returnedScore.CalculatedAt);
        _influencers.Verify(repository => repository.AddClientInfluencerAsync(It.Is<ClientInfluencer>(link =>
            link.ClientId == ClientId && link.InfluencerId == InfluencerId && link.AiReview == string.Empty)), Times.Once);
        _influencers.Verify(repository => repository.CreateAsync(It.IsAny<Influencers>()), Times.Never);
        _influencers.Verify(repository => repository.AddScoreAsync(It.IsAny<InfluencerScore>()), Times.Never);
    }

    [Fact]
    public async Task SaveRecommendedAsync_ExistingChannelIsAlreadyLinked_ReturnsProfileWithoutNewWrites()
    {
        var stored = CreateInfluencer();
        SetupExistingChannel(stored);
        _influencers.Setup(repository => repository.ClientInfluencerExistsAsync(ClientId, InfluencerId)).ReturnsAsync(true);

        var result = await _service.SaveRecommendedAsync(CreateRecommendation(), ClientId);

        AssertProfile(result, stored);
        Assert.Null(result.Score);
        _influencers.Verify(repository => repository.CreateAsync(It.IsAny<Influencers>()), Times.Never);
        _influencers.Verify(repository => repository.AddScoreAsync(It.IsAny<InfluencerScore>()), Times.Never);
        _influencers.Verify(repository => repository.AddClientInfluencerAsync(It.IsAny<ClientInfluencer>()), Times.Never);
    }

    [Fact]
    public async Task SaveRecommendedAsync_ScoreWriteFails_PropagatesErrorWithoutCreatingClientLink()
    {
        var failure = new InvalidOperationException("Score write failed.");
        _influencers.Setup(repository => repository.GetByInfluencerIdAsync(ChannelId)).ReturnsAsync((Influencers?)null);
        _influencers.Setup(repository => repository.CreateAsync(It.IsAny<Influencers>()))
            .Callback<Influencers>(profile => profile.Id = InfluencerId)
            .Returns(Task.CompletedTask);
        _influencers.Setup(repository => repository.AddScoreAsync(It.Is<InfluencerScore>(score =>
            score.InfluencerId == InfluencerId))).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.SaveRecommendedAsync(CreateRecommendation(), ClientId));

        Assert.Same(failure, exception);
        _influencers.Verify(repository => repository.AddClientInfluencerAsync(It.IsAny<ClientInfluencer>()), Times.Never);
    }

    [Fact]
    public async Task RecommendAsync_DescriptionProducesCriteria_ReturnsSearchResultsForRequestedFilters()
    {
        using var cancellation = new CancellationTokenSource();
        var filters = new InfluencerRecommendationFiltersModel
        {
            Description = "Commuter bicycles",
            Country = "UA",
            Tags = ["cycling"],
            MinFollowersCount = 500,
            MinAvgViews = 100,
            ResultCount = 2
        };
        var criteria = new ProductCriteriaModel { ChannelTags = ["bicycles"], VideoTags = ["commuting"] };
        var recommendations = new List<RecommendedChannelModel>
        {
            new() { ChannelId = "bike-reviews", TotalScore = 80 },
            new() { ChannelId = "city-cycling", TotalScore = 70 }
        };
        _productAi.Setup(ai => ai.ParseProductDescriptionAsync("Commuter bicycles", cancellation.Token))
            .ReturnsAsync(criteria);
        _search.Setup(search => search.RecommendBloggersAsync(criteria, filters)).ReturnsAsync(recommendations);

        var results = await _service.RecommendAsync(filters, cancellation.Token);

        Assert.Equal(new[] { "bike-reviews", "city-cycling" }, results.Select(result => result.ChannelId));
    }

    [Fact]
    public async Task RecommendAsync_DescriptionParsingIsCanceled_SkipsSearchAndPropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var filters = new InfluencerRecommendationFiltersModel { Description = "Commuter bicycles" };
        _productAi.Setup(ai => ai.ParseProductDescriptionAsync("Commuter bicycles", cancellation.Token))
            .Returns(Task.FromCanceled<ProductCriteriaModel>(cancellation.Token));

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.RecommendAsync(filters, cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        _search.VerifyNoOtherCalls();
    }

    private void SetupExistingChannel(Influencers influencer, params InfluencerScore[] scores)
    {
        _influencers.Setup(repository => repository.GetByInfluencerIdAsync(ChannelId)).ReturnsAsync(influencer);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
            It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { InfluencerId })))).ReturnsAsync(scores.ToList());
    }

    private static Influencers CreateInfluencer(int id = InfluencerId) => new()
    {
        Id = id,
        InfluencerId = $"channel-{id}",
        ChannelName = $"Channel {id}",
        ChannelUrl = $"https://example.test/channels/{id}",
        AvatarUrl = $"https://example.test/avatars/{id}.png",
        Platform = "YouTube",
        Description = "A channel about bikes.",
        Country = "UA",
        Lenguage = "uk",
        FollowersCount = 1050
    };

    private static RecommendedChannelModel CreateRecommendation() => new()
    {
        ChannelId = ChannelId,
        ChannelName = "Channel 10",
        ChannelUrl = "https://example.test/channels/10",
        AvatarUrl = "https://example.test/avatars/10.png",
        Description = "A channel about bikes.",
        CountryCode = "UA",
        Language = "uk",
        FollowersCount = 1050,
        EngagementRate = 3.25f,
        VideoCount = 8,
        AvgView = 1200,
        AvgLike = 42,
        AvgComment = 5,
        TotalScore = 81,
        BrandFitScore = 64.5m,
        PredictedEngagement = 39m,
        AiReview = "Relevant channel"
    };

    private static void AssertProfile(InfluencerResponseModel actual, Influencers expected)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Platform, actual.Platform);
        Assert.Equal(expected.ChannelName, actual.ChannelName);
        Assert.Equal(expected.ChannelUrl, actual.ChannelUrl);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.Country, actual.Country);
        Assert.Equal(expected.AvatarUrl, actual.AvatarUrl);
        Assert.Equal(expected.FollowersCount, actual.FollowersCount);
    }
}
