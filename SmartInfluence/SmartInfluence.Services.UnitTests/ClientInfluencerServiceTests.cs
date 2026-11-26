using Moq;
using SmartInfluence.Data.Entities;
using SmartInfluence.Data.Interfaces;
using SmartInfluence.Services.Models;
using SmartInfluence.Services.Services;

namespace SmartInfluence.Services.Tests;

public class ClientInfluencerServiceTests
{
    private const int ClientId = 42;
    private const int InfluencerId = 10;
    private const int LinkId = 100;
    private const int OriginalTotalScore = 75;
    private const decimal OriginalBrandFitScore = 68.5m;
    private const string OriginalAiReview = "Original review";
    private const decimal OriginalPredictedEngagement = 16.25m;

    private readonly Mock<IClientInfluencerRepository> _links = new(MockBehavior.Strict);
    private readonly Mock<IInfluencerRepository> _influencers = new(MockBehavior.Strict);
    private readonly ClientInfluencerService _service;

    public ClientInfluencerServiceTests()
    {
        _service = new ClientInfluencerService(_links.Object, _influencers.Object);
    }

    [Fact]
    public async Task GetAllAsync_LinksHaveMixedInfluencersAndScores_ReturnsMappedCardsWithMatchingScores()
    {
        var first = CreateLink(LinkId, InfluencerId);
        var missingInfluencer = CreateLink(101, 20);
        missingInfluencer.Influencer = null;
        var unscored = CreateLink(102, 30);
        var last = CreateLink(103, 40);
        var calculatedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var firstScore = new InfluencerScore
        {
            InfluencerId = InfluencerId,
            EngagementRate = 3.25m,
            PostsCount = 6,
            AvgViews = 100.5m,
            AvgLikes = 12.75m,
            AvgComments = 1.25m,
            CalculatedAt = calculatedAt
        };
        var lastScore = new InfluencerScore
        {
            InfluencerId = 40,
            EngagementRate = 7.5m,
            CalculatedAt = calculatedAt.AddDays(1)
        };
        _links.Setup(repository => repository.GetAllClientInfluencersAsync(ClientId))
            .ReturnsAsync([first, missingInfluencer, unscored, last]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
                It.Is<IEnumerable<int>>(ids => ids.Order().SequenceEqual(new[] { InfluencerId, 30, 40 }))))
            .ReturnsAsync([lastScore, firstScore]);

        var results = await _service.GetAllAsync(ClientId);

        Assert.Collection(results,
            card =>
            {
                Assert.Equal(LinkId, card.Id);
                Assert.Equal(InfluencerId, card.InfluenceId);
                Assert.Equal("channel-10", card.ChannelId);
                Assert.Equal("Channel 10", card.ChannelName);
                Assert.Equal("https://example.test/channels/10", card.ChannelUrl);
                Assert.Equal("https://example.test/avatars/10.png", card.AvatarUrl);
                Assert.Equal("YouTube", card.Platform);
                Assert.Equal("Test channel", card.Description);
                Assert.Equal("UA", card.Country);
                Assert.Equal("uk", card.Lenguage);
                Assert.Equal(1050, card.FollowersCount);
                Assert.Equal(OriginalTotalScore, card.TotalScore);
                Assert.Equal(OriginalBrandFitScore, card.BrandFitScore);
                Assert.Equal(OriginalAiReview, card.AiReview);
                Assert.Equal(Status.Inactive, card.Status);
                Assert.Equal(OriginalPredictedEngagement, card.PredictedEngagement);

                var score = Assert.IsType<InfluencerScoreModel>(card.InfluencerScore);
                Assert.Equal(3.25f, score.EngagementRate);
                Assert.Equal(6, score.PostCount);
                Assert.Equal(100.5m, score.AvgViews);
                Assert.Equal(12.75m, score.AvgLikes);
                Assert.Equal(1.25m, score.AvgComments);
                Assert.Equal(calculatedAt, score.CalculatedAt);
            },
            card =>
            {
                Assert.Equal(102, card.Id);
                Assert.Equal(30, card.InfluenceId);
                Assert.Null(card.InfluencerScore);
            },
            card =>
            {
                Assert.Equal(103, card.Id);
                Assert.Equal(40, card.InfluenceId);
                Assert.Equal(7.5f, Assert.IsType<InfluencerScoreModel>(card.InfluencerScore).EngagementRate);
            });
    }

    [Fact]
    public async Task GetAllAsync_ClientHasNoLinks_ReturnsEmptyList()
    {
        _links.Setup(repository => repository.GetAllClientInfluencersAsync(ClientId)).ReturnsAsync([]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
            It.Is<IEnumerable<int>>(ids => !ids.Any()))).ReturnsAsync([]);

        var results = await _service.GetAllAsync(ClientId);

        Assert.Empty(results);
    }

    [Fact]
    public async Task GetAllAsync_ScoreLookupFails_PropagatesRepositoryError()
    {
        var link = CreateLink();
        var failure = new InvalidOperationException("Score lookup failed.");
        _links.Setup(repository => repository.GetAllClientInfluencersAsync(ClientId)).ReturnsAsync([link]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
            It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { InfluencerId })))).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.GetAllAsync(ClientId));

        Assert.Same(failure, exception);
    }

    [Theory]
    [InlineData(90, "", 90, "")]
    [InlineData(null, "Revised review", OriginalTotalScore, "Revised review")]
    [InlineData(0, null, 0, OriginalAiReview)]
    public async Task UpdateAsync_PartialUpdate_PersistsSuppliedFieldsAndPreservesOtherValues(
        int? totalScore, string? aiReview, int expectedTotalScore, string expectedAiReview)
    {
        var link = CreateLink();
        var model = new UpdateClientInfluencerModel { TotalScore = totalScore, AiReview = aiReview };
        SetupLinkLookup(link);
        _links.Setup(repository => repository.UpdateAsync(It.IsAny<ClientInfluencer>())).Returns(Task.CompletedTask);

        var updated = await _service.UpdateAsync(ClientId, InfluencerId, model);

        Assert.True(updated);
        _links.Verify(repository => repository.UpdateAsync(It.Is<ClientInfluencer>(persisted =>
            persisted.Id == LinkId &&
            persisted.ClientId == ClientId &&
            persisted.InfluencerId == InfluencerId &&
            persisted.TotalScore == expectedTotalScore &&
            persisted.BrandFitScore == OriginalBrandFitScore &&
            persisted.AiReview == expectedAiReview &&
            persisted.Status == Status.Inactive &&
            persisted.PredictedEngagement == OriginalPredictedEngagement)), Times.Once);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(94.5, 27.25)]
    public async Task UpdateAsync_EngagementAndStatusSupplied_PersistsValues(
        double brandFitScore, double predictedEngagement)
    {
        var model = new UpdateClientInfluencerModel
        {
            BrandFitScore = (decimal)brandFitScore,
            PredictedEngagement = (decimal)predictedEngagement,
            Status = Status.Active
        };
        SetupLinkLookup(CreateLink());
        _links.Setup(repository => repository.UpdateAsync(It.IsAny<ClientInfluencer>())).Returns(Task.CompletedTask);

        var updated = await _service.UpdateAsync(ClientId, InfluencerId, model);

        Assert.True(updated);
        _links.Verify(repository => repository.UpdateAsync(It.Is<ClientInfluencer>(persisted =>
            persisted.Id == LinkId &&
            persisted.ClientId == ClientId &&
            persisted.InfluencerId == InfluencerId &&
            persisted.BrandFitScore == (decimal)brandFitScore &&
            persisted.PredictedEngagement == (decimal)predictedEngagement &&
            persisted.Status == Status.Active &&
            persisted.TotalScore == OriginalTotalScore &&
            persisted.AiReview == OriginalAiReview)), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_LinkIsMissing_ReturnsFalseWithoutPersisting()
    {
        SetupLinkLookup(null);

        var updated = await _service.UpdateAsync(ClientId, InfluencerId, new UpdateClientInfluencerModel());

        Assert.False(updated);
        _links.Verify(repository => repository.UpdateAsync(It.IsAny<ClientInfluencer>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_PersistenceFails_PropagatesRepositoryError()
    {
        var link = CreateLink();
        var failure = new InvalidOperationException("Update failed.");
        SetupLinkLookup(link);
        _links.Setup(repository => repository.UpdateAsync(link)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateAsync(ClientId, InfluencerId, new UpdateClientInfluencerModel { TotalScore = 90 }));

        Assert.Same(failure, exception);
    }

    [Fact]
    public async Task DeleteAsync_LinkIsMissing_ReturnsFalseWithoutDeleting()
    {
        SetupLinkLookup(null);

        var deleted = await _service.DeleteAsync(ClientId, InfluencerId);

        Assert.False(deleted);
        _links.Verify(repository => repository.DeleteAsync(It.IsAny<ClientInfluencer>()), Times.Never);
        _links.Verify(repository => repository.ExistsByInfluencerIdAsync(It.IsAny<int>()), Times.Never);
        _influencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_InfluencerIsShared_DeletesOnlyClientLink()
    {
        var link = CreateLink();
        var sequence = new MockSequence();
        SetupLinkLookup(link);
        _links.InSequence(sequence).Setup(repository => repository.DeleteAsync(link)).Returns(Task.CompletedTask);
        _links.InSequence(sequence).Setup(repository => repository.ExistsByInfluencerIdAsync(InfluencerId))
            .ReturnsAsync(true);

        var deleted = await _service.DeleteAsync(ClientId, InfluencerId);

        Assert.True(deleted);
        _links.Verify(repository => repository.DeleteAsync(link), Times.Once);
        _links.Verify(repository => repository.ExistsByInfluencerIdAsync(InfluencerId), Times.Once);
        _influencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_UnsharedInfluencerIsMissing_DeletesOnlyClientLink()
    {
        var link = CreateLink();
        SetupLinkLookup(link);
        _links.Setup(repository => repository.DeleteAsync(link)).Returns(Task.CompletedTask);
        _links.Setup(repository => repository.ExistsByInfluencerIdAsync(InfluencerId)).ReturnsAsync(false);
        _influencers.Setup(repository => repository.GetByIdAsync(InfluencerId)).ReturnsAsync((Influencers?)null);

        var deleted = await _service.DeleteAsync(ClientId, InfluencerId);

        Assert.True(deleted);
        _links.Verify(repository => repository.DeleteAsync(link), Times.Once);
        _influencers.Verify(repository => repository.GetByIdAsync(InfluencerId), Times.Once);
        _influencers.Verify(repository => repository.DeleteScoresByInfluencerIdAsync(It.IsAny<int>()), Times.Never);
        _influencers.Verify(repository => repository.DeleteAsync(It.IsAny<Influencers>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_InfluencerHasNoOtherLinks_DeletesLinkThenScoresThenInfluencer()
    {
        var link = CreateLink();
        var influencer = link.Influencer!;
        var sequence = new MockSequence();
        SetupLinkLookup(link);
        _links.InSequence(sequence).Setup(repository => repository.DeleteAsync(link)).Returns(Task.CompletedTask);
        _links.InSequence(sequence).Setup(repository => repository.ExistsByInfluencerIdAsync(InfluencerId))
            .ReturnsAsync(false);
        _influencers.InSequence(sequence).Setup(repository => repository.GetByIdAsync(InfluencerId))
            .ReturnsAsync(influencer);
        _influencers.InSequence(sequence).Setup(repository => repository.DeleteScoresByInfluencerIdAsync(InfluencerId))
            .Returns(Task.CompletedTask);
        _influencers.InSequence(sequence).Setup(repository => repository.DeleteAsync(influencer))
            .Returns(Task.CompletedTask);

        var deleted = await _service.DeleteAsync(ClientId, InfluencerId);

        Assert.True(deleted);
        _influencers.Verify(repository => repository.DeleteAsync(influencer), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_LinkDeletionFails_PropagatesErrorWithoutCheckingForOrphans()
    {
        var link = CreateLink();
        var failure = new InvalidOperationException("Link deletion failed.");
        SetupLinkLookup(link);
        _links.Setup(repository => repository.DeleteAsync(link)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.DeleteAsync(ClientId, InfluencerId));

        Assert.Same(failure, exception);
        _links.Verify(repository => repository.ExistsByInfluencerIdAsync(It.IsAny<int>()), Times.Never);
        _influencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_ScoreDeletionFails_PropagatesErrorWithoutDeletingInfluencer()
    {
        var link = CreateLink();
        var failure = new InvalidOperationException("Score deletion failed.");
        SetupLinkLookup(link);
        _links.Setup(repository => repository.DeleteAsync(link)).Returns(Task.CompletedTask);
        _links.Setup(repository => repository.ExistsByInfluencerIdAsync(InfluencerId)).ReturnsAsync(false);
        _influencers.Setup(repository => repository.GetByIdAsync(InfluencerId)).ReturnsAsync(link.Influencer);
        _influencers.Setup(repository => repository.DeleteScoresByInfluencerIdAsync(InfluencerId)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.DeleteAsync(ClientId, InfluencerId));

        Assert.Same(failure, exception);
        _links.Verify(repository => repository.DeleteAsync(link), Times.Once);
        _influencers.Verify(repository => repository.DeleteAsync(It.IsAny<Influencers>()), Times.Never);
    }

    private void SetupLinkLookup(ClientInfluencer? link)
    {
        _links.Setup(repository => repository.GetByClientAndInfluencerAsync(ClientId, InfluencerId)).ReturnsAsync(link);
    }

    private static ClientInfluencer CreateLink(int id = LinkId, int influencerId = InfluencerId) => new()
    {
        Id = id,
        ClientId = ClientId,
        InfluencerId = influencerId,
        TotalScore = OriginalTotalScore,
        BrandFitScore = OriginalBrandFitScore,
        AiReview = OriginalAiReview,
        Status = Status.Inactive,
        PredictedEngagement = OriginalPredictedEngagement,
        Influencer = new Influencers
        {
            Id = influencerId,
            InfluencerId = $"channel-{influencerId}",
            ChannelName = $"Channel {influencerId}",
            ChannelUrl = $"https://example.test/channels/{influencerId}",
            AvatarUrl = $"https://example.test/avatars/{influencerId}.png",
            Platform = "YouTube",
            Description = "Test channel",
            Country = "UA",
            Lenguage = "uk",
            FollowersCount = 1050
        }
    };
}
