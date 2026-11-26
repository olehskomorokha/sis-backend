using Microsoft.Extensions.Configuration;
using Moq;
using SmartInfluence.Services.Exceptions;
using SmartInfluence.Services.Interfaces;
using SmartInfluence.Services.Models;
using SmartInfluence.Services.Services;

namespace SmartInfluence.Services.Tests;

public class ProductQueryAiServiceTests
{
    private const string ChannelId = "test-channel-id";

    private readonly Mock<IElasticsearchService> _elasticsearchService = new(MockBehavior.Strict);

    [Fact]
    public void Constructor_ApiKeyIsMissing_ThrowsInvalidOperationException()
    {
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => new ProductQueryAiService(configuration, _elasticsearchService.Object));

        Assert.Contains("OpenAI:ApiKey", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public async Task ParseProductDescriptionAsync_DescriptionIsBlank_ThrowsInvalidProductDescriptionException(
        string? description)
    {
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<InvalidProductDescriptionException>(
            () => service.ParseProductDescriptionAsync(description!, CancellationToken.None));

        Assert.Equal("invalid_product_description", exception.Code);
        Assert.Equal("Product description is required.", exception.Message);
        _elasticsearchService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AiChannelReviewAsync_ChannelIsMissing_ReturnsEmptyReview()
    {
        var service = CreateService();
        _elasticsearchService.Setup(search => search.GetById(ChannelId))
            .ReturnsAsync((YouTubeBloggerDocument)null!);

        var result = await service.AiChannelReviewAsync(ChannelId);

        Assert.Empty(result);
        _elasticsearchService.Verify(search => search.GetById(ChannelId), Times.Once);
    }

    [Fact]
    public async Task AiChannelReviewAsync_ChannelLookupFails_PropagatesSearchException()
    {
        var service = CreateService();
        var failure = new InvalidOperationException("Channel lookup failed.");
        _elasticsearchService.Setup(search => search.GetById(ChannelId)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AiChannelReviewAsync(ChannelId));

        Assert.Same(failure, exception);
        _elasticsearchService.Verify(search => search.GetById(ChannelId), Times.Once);
    }

    private ProductQueryAiService CreateService()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenAI:ApiKey"] = "test-api-key"
            })
            .Build();

        return new ProductQueryAiService(configuration, _elasticsearchService.Object);
    }
}
