using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Moq;
using SmartInfluence.Data.Entities;
using SmartInfluence.Data.Interfaces;
using SmartInfluence.Services.Exceptions;
using SmartInfluence.Services.Models;
using SmartInfluence.Services.Services;

namespace SmartInfluence.Services.Tests;

public class ClientServiceTests
{
    private const int ClientId = 42;
    private const string Brand = "Northwind";
    private const string Email = "client@example.test";
    private const string UnchangedPassword = "stored-password-value";
    private const string JwtIssuer = "smart-influence-test-issuer";
    private const string JwtAudience = "smart-influence-test-audience";
    private const string JwtKey = "test signing key with more than 32 bytes";

    private static readonly DateTime CreatedAt = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IClientRepository> _clients = new(MockBehavior.Strict);
    private readonly Mock<IClientInfluencerRepository> _clientInfluencers = new(MockBehavior.Strict);
    private readonly Mock<IInfluencerRepository> _influencers = new(MockBehavior.Strict);
    private readonly ClientService _service;

    public ClientServiceTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:Key"] = JwtKey
            })
            .Build();

        _service = new ClientService(_clients.Object, _clientInfluencers.Object, _influencers.Object, configuration);
    }

    [Fact]
    public async Task GetAllAsync_ClientsExist_ReturnsMappedClientsInRepositoryOrder()
    {
        var first = CreateClient();
        var second = new Client
        {
            Id = 7,
            Brand = "Contoso",
            Email = "contoso@example.test",
            Password = "another-stored-password",
            CreatedAt = CreatedAt.AddDays(-1)
        };
        _clients.Setup(repository => repository.GetAllAsync()).ReturnsAsync([first, second]);

        var result = await _service.GetAllAsync();

        Assert.Collection(result,
            client => AssertClient(client, first),
            client => AssertClient(client, second));
    }

    [Fact]
    public async Task GetAllAsync_NoClients_ReturnsEmptyList()
    {
        _clients.Setup(repository => repository.GetAllAsync()).ReturnsAsync([]);

        var result = await _service.GetAllAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetByIdAsync_ClientExists_ReturnsMappedClient()
    {
        var client = CreateClient();
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync(client);

        var result = await _service.GetByIdAsync(ClientId);

        AssertClient(result, client);
    }

    [Fact]
    public async Task GetByIdAsync_ClientIsMissing_ThrowsArgumentNullException()
    {
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync((Client?)null);

        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.GetByIdAsync(ClientId));
    }

    [Fact]
    public async Task CreateAsync_EmailIsAvailable_PersistsClientWithVerifiablePasswordHash()
    {
        const string password = "a test password";
        var model = new CreateClientModel { Brand = Brand, Email = Email, Password = password };
        Client? persisted = null;
        _clients.Setup(repository => repository.GetByEmailAsync(Email)).ReturnsAsync((Client?)null);
        _clients.Setup(repository => repository.CreateAsync(It.IsAny<Client>()))
            .Callback<Client>(client => persisted = client)
            .Returns(Task.CompletedTask);

        var before = DateTime.UtcNow;
        await _service.CreateAsync(model);
        var after = DateTime.UtcNow;

        Assert.NotNull(persisted);
        Assert.Equal(Brand, persisted.Brand);
        Assert.Equal(Email, persisted.Email);
        Assert.InRange(persisted.CreatedAt, before, after);
        Assert.NotEqual(password, persisted.Password);
        Assert.True(BCrypt.Net.BCrypt.Verify(password, persisted.Password));
        Assert.False(BCrypt.Net.BCrypt.Verify("an incorrect password", persisted.Password));
        _clients.Verify(repository => repository.CreateAsync(It.IsAny<Client>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_EmailIsAlreadyRegistered_ThrowsRegisterExceptionWithoutPersisting()
    {
        var model = new CreateClientModel { Brand = Brand, Email = Email, Password = "a test password" };
        _clients.Setup(repository => repository.GetByEmailAsync(Email)).ReturnsAsync(CreateClient());

        await Assert.ThrowsAsync<RegisterException>(() => _service.CreateAsync(model));

        _clients.Verify(repository => repository.CreateAsync(It.IsAny<Client>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_PasswordCannotBeHashed_ThrowsPasswordHashingExceptionWithoutPersisting()
    {
        var model = new CreateClientModel { Brand = Brand, Email = Email, Password = null! };
        _clients.Setup(repository => repository.GetByEmailAsync(Email)).ReturnsAsync((Client?)null);

        var exception = await Assert.ThrowsAsync<PasswordHashingException>(() => _service.CreateAsync(model));

        Assert.Equal("failed_to_hash", exception.Code);
        _clients.Verify(repository => repository.CreateAsync(It.IsAny<Client>()), Times.Never);
    }

    [Theory]
    [InlineData("New brand", "new@example.test", "New brand", "new@example.test")]
    [InlineData(null, "new@example.test", Brand, "new@example.test")]
    [InlineData("New brand", "", "New brand", Email)]
    [InlineData(" \t ", null, Brand, Email)]
    public async Task UpdateAsync_ClientExists_PersistsOnlyNonblankSettings(
        string? brand, string? email, string expectedBrand, string expectedEmail)
    {
        var model = new UpdateClientModel { Brand = brand, Email = email };
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync(CreateClient());
        _clients.Setup(repository => repository.UpdateAsync(It.IsAny<Client>())).Returns(Task.CompletedTask);

        var result = await _service.UpdateAsync(ClientId, model);

        Assert.True(result);
        _clients.Verify(repository => repository.UpdateAsync(It.Is<Client>(client =>
            client.Id == ClientId &&
            client.Brand == expectedBrand &&
            client.Email == expectedEmail &&
            client.Password == UnchangedPassword &&
            client.CreatedAt == CreatedAt)), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_ClientIsMissing_ReturnsFalseWithoutPersisting()
    {
        var model = new UpdateClientModel { Brand = "New brand" };
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync((Client?)null);

        var result = await _service.UpdateAsync(ClientId, model);

        Assert.False(result);
        _clients.Verify(repository => repository.UpdateAsync(It.IsAny<Client>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_ModelIsNull_ThrowsArgumentNullExceptionBeforeRepositoryAccess()
    {
        var exception = await Assert.ThrowsAsync<ArgumentNullException>(() => _service.UpdateAsync(ClientId, null!));

        Assert.Equal("model", exception.ParamName);
        _clients.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetInfluencersByClientIdAsync_InfluencersHaveMixedScores_MapsScoresByInfluencerId()
    {
        var first = CreateInfluencer(10);
        var unscored = CreateInfluencer(20);
        var last = CreateInfluencer(30);
        var firstScore = new InfluencerScore
        {
            InfluencerId = first.Id,
            EngagementRate = 3.25m,
            PostsCount = 6,
            AvgViews = 100.5m,
            AvgLikes = 12.75m,
            AvgComments = 1.25m,
            CalculatedAt = CreatedAt.AddDays(1)
        };
        var lastScore = new InfluencerScore
        {
            InfluencerId = last.Id,
            EngagementRate = 5.5m,
            PostsCount = 9,
            AvgViews = 250m,
            AvgLikes = 20m,
            AvgComments = 7m,
            CalculatedAt = CreatedAt.AddDays(2)
        };
        _influencers.Setup(repository => repository.GetByClientIdAsync(ClientId))
            .ReturnsAsync([first, unscored, last]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
                It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { 10, 20, 30 }))))
            .ReturnsAsync([lastScore, firstScore]);

        var result = await _service.GetInfluencersByClientIdAsync(ClientId);

        Assert.Collection(result,
            influencer =>
            {
                AssertInfluencer(influencer, first);
                var score = Assert.IsType<InfluencerScoreModel>(influencer.Score);
                Assert.Equal(3.25f, score.EngagementRate);
                Assert.Equal(6, score.PostCount);
                Assert.Equal(100.5m, score.AvgViews);
                Assert.Equal(12.75m, score.AvgLikes);
                Assert.Equal(1.25m, score.AvgComments);
                Assert.Equal(firstScore.CalculatedAt, score.CalculatedAt);
            },
            influencer =>
            {
                AssertInfluencer(influencer, unscored);
                Assert.Null(influencer.Score);
            },
            influencer =>
            {
                AssertInfluencer(influencer, last);
                var score = Assert.IsType<InfluencerScoreModel>(influencer.Score);
                Assert.Equal(5.5f, score.EngagementRate);
                Assert.Equal(lastScore.CalculatedAt, score.CalculatedAt);
            });
    }

    [Fact]
    public async Task GetInfluencersByClientIdAsync_NoInfluencers_ReturnsEmptyList()
    {
        _influencers.Setup(repository => repository.GetByClientIdAsync(ClientId)).ReturnsAsync([]);
        _influencers.Setup(repository => repository.GetLatestScoresByInfluencerIdsAsync(
            It.Is<IEnumerable<int>>(ids => !ids.Any()))).ReturnsAsync([]);

        var result = await _service.GetInfluencersByClientIdAsync(ClientId);

        Assert.Empty(result);
    }

    [Fact]
    public async Task LoginAsync_ValidCredentials_ReturnsSignedJwtWithClientClaimsAndExpiry()
    {
        const string password = "correct test password";
        var model = new LoginClientModel { Email = Email, Password = password };
        var client = CreateClient();
        client.Password = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 4);
        _clients.Setup(repository => repository.GetByEmailAsync(Email)).ReturnsAsync(client);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var tokenParameters = new TokenValidationParameters
        {
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = JwtIssuer,
            ValidateAudience = true,
            ValidAudience = JwtAudience,
            ValidateLifetime = false
        };

        var before = DateTime.UtcNow;
        var token = await _service.LoginAsync(model);
        var after = DateTime.UtcNow;

        var principal = handler.ValidateToken(token, tokenParameters, out var validatedToken);
        Assert.Equal(Email, principal.FindFirstValue(ClaimTypes.Email));
        Assert.Equal(ClientId.ToString(CultureInfo.InvariantCulture), principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.InRange(validatedToken.ValidTo, before.AddDays(60).AddSeconds(-1), after.AddDays(60));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginAsync_InvalidCredentials_ThrowsSameLoginException(bool clientExists)
    {
        var model = new LoginClientModel { Email = Email, Password = "wrong password" };
        var client = clientExists ? CreateClient() : null;
        if (client is not null)
        {
            client.Password = BCrypt.Net.BCrypt.HashPassword("correct test password", workFactor: 4);
        }
        _clients.Setup(repository => repository.GetByEmailAsync(Email)).ReturnsAsync(client);

        var exception = await Assert.ThrowsAsync<LoginException>(() => _service.LoginAsync(model));

        Assert.Equal("invalid_credentials", exception.Code);
        Assert.Equal("Invalid email or password.", exception.Message);
    }

    [Fact]
    public async Task LoginAsync_ModelIsNull_ThrowsArgumentNullExceptionBeforeRepositoryAccess()
    {
        var exception = await Assert.ThrowsAsync<ArgumentNullException>(() => _service.LoginAsync(null!));

        Assert.Equal("model", exception.ParamName);
        _clients.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_ClientIsMissing_DoesNotDeleteOrLookUpInfluencers()
    {
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync((Client?)null);

        await _service.DeleteAsync(ClientId);

        _clients.Verify(repository => repository.DeleteAsync(It.IsAny<int>()), Times.Never);
        _influencers.VerifyNoOtherCalls();
        _clientInfluencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_ClientHasNoInfluencers_DeletesClientOnly()
    {
        var sequence = new MockSequence();
        _clients.InSequence(sequence).Setup(repository => repository.GetByIdAsync(ClientId))
            .ReturnsAsync(CreateClient());
        _influencers.InSequence(sequence).Setup(repository => repository.GetByClientIdAsync(ClientId))
            .ReturnsAsync([]);
        _clients.InSequence(sequence).Setup(repository => repository.DeleteAsync(ClientId))
            .Returns(Task.CompletedTask);

        await _service.DeleteAsync(ClientId);

        _clients.Verify(repository => repository.DeleteAsync(ClientId), Times.Once);
        _clientInfluencers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAsync_InfluencersIncludeDuplicatesAndSharedLinks_CleansUpEachOrphanOnce()
    {
        var orphan = CreateInfluencer(10);
        var shared = CreateInfluencer(20);
        var secondOrphan = CreateInfluencer(30);
        var sequence = new MockSequence();
        _clients.InSequence(sequence).Setup(repository => repository.GetByIdAsync(ClientId))
            .ReturnsAsync(CreateClient());
        _influencers.InSequence(sequence).Setup(repository => repository.GetByClientIdAsync(ClientId))
            .ReturnsAsync([orphan, shared, CreateInfluencer(orphan.Id), CreateInfluencer(shared.Id), secondOrphan]);
        _clients.InSequence(sequence).Setup(repository => repository.DeleteAsync(ClientId))
            .Returns(Task.CompletedTask);
        _clientInfluencers.InSequence(sequence)
            .Setup(repository => repository.ExistsByInfluencerIdAsync(orphan.Id)).ReturnsAsync(false);
        _influencers.InSequence(sequence).Setup(repository => repository.DeleteScoresByInfluencerIdAsync(orphan.Id))
            .Returns(Task.CompletedTask);
        _influencers.InSequence(sequence).Setup(repository => repository.DeleteAsync(orphan)).Returns(Task.CompletedTask);
        _clientInfluencers.InSequence(sequence)
            .Setup(repository => repository.ExistsByInfluencerIdAsync(shared.Id)).ReturnsAsync(true);
        _clientInfluencers.InSequence(sequence)
            .Setup(repository => repository.ExistsByInfluencerIdAsync(secondOrphan.Id)).ReturnsAsync(false);
        _influencers.InSequence(sequence)
            .Setup(repository => repository.DeleteScoresByInfluencerIdAsync(secondOrphan.Id)).Returns(Task.CompletedTask);
        _influencers.InSequence(sequence).Setup(repository => repository.DeleteAsync(secondOrphan))
            .Returns(Task.CompletedTask);

        await _service.DeleteAsync(ClientId);

        _clients.Verify(repository => repository.DeleteAsync(ClientId), Times.Once);
        _clientInfluencers.Verify(repository => repository.ExistsByInfluencerIdAsync(orphan.Id), Times.Once);
        _clientInfluencers.Verify(repository => repository.ExistsByInfluencerIdAsync(shared.Id), Times.Once);
        _clientInfluencers.Verify(repository => repository.ExistsByInfluencerIdAsync(secondOrphan.Id), Times.Once);
        _influencers.Verify(repository => repository.DeleteScoresByInfluencerIdAsync(orphan.Id), Times.Once);
        _influencers.Verify(repository => repository.DeleteAsync(orphan), Times.Once);
        _influencers.Verify(repository => repository.DeleteScoresByInfluencerIdAsync(shared.Id), Times.Never);
        _influencers.Verify(repository => repository.DeleteAsync(It.Is<Influencers>(item => item.Id == shared.Id)),
            Times.Never);
        _influencers.Verify(repository => repository.DeleteScoresByInfluencerIdAsync(secondOrphan.Id), Times.Once);
        _influencers.Verify(repository => repository.DeleteAsync(secondOrphan), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_ClientDeletionFails_PropagatesErrorWithoutCleaningUpInfluencers()
    {
        var influencer = CreateInfluencer(10);
        var failure = new InvalidOperationException("Client deletion failed.");
        _clients.Setup(repository => repository.GetByIdAsync(ClientId)).ReturnsAsync(CreateClient());
        _influencers.Setup(repository => repository.GetByClientIdAsync(ClientId)).ReturnsAsync([influencer]);
        _clients.Setup(repository => repository.DeleteAsync(ClientId)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteAsync(ClientId));

        Assert.Same(failure, exception);
        _clientInfluencers.VerifyNoOtherCalls();
        _influencers.Verify(repository => repository.DeleteScoresByInfluencerIdAsync(It.IsAny<int>()), Times.Never);
        _influencers.Verify(repository => repository.DeleteAsync(It.IsAny<Influencers>()), Times.Never);
    }

    private static Client CreateClient() => new()
    {
        Id = ClientId,
        Brand = Brand,
        Email = Email,
        Password = UnchangedPassword,
        CreatedAt = CreatedAt
    };

    private static Influencers CreateInfluencer(int id) => new()
    {
        Id = id,
        InfluencerId = $"channel-{id}",
        Platform = "YouTube",
        ChannelName = $"Channel {id}",
        ChannelUrl = $"https://example.test/channels/{id}",
        AvatarUrl = $"https://example.test/avatars/{id}.png",
        Description = "Test channel",
        Country = "UA",
        Lenguage = "uk",
        FollowersCount = 1050
    };

    private static void AssertClient(ClientResponseModel actual, Client expected)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Brand, actual.Brand);
        Assert.Equal(expected.Email, actual.Email);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
    }

    private static void AssertInfluencer(InfluencerResponseModel actual, Influencers expected)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Platform, actual.Platform);
        Assert.Equal(expected.ChannelName, actual.ChannelName);
        Assert.Equal(expected.ChannelUrl, actual.ChannelUrl);
        Assert.Equal(expected.AvatarUrl, actual.AvatarUrl);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.Country, actual.Country);
        Assert.Equal(expected.FollowersCount, actual.FollowersCount);
    }
}
