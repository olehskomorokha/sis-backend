using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SmartInfluence.Data.Interfaces;
using SmartInfluence.Services.Exceptions;
using SmartInfluence.Services.Interfaces;
using SmartInfluence.Services.Mappers;
using SmartInfluence.Services.Models;

namespace SmartInfluence.Services.Services;

public class ClientService : IClientService
{
    private readonly IClientRepository _clientRepository;
    private readonly IClientInfluencerRepository _clientInfluencerRepository;
    private readonly IInfluencerRepository _influencerRepository;
    private readonly IConfiguration _configuration;

    public ClientService(
        IClientRepository clientRepository,
        IClientInfluencerRepository clientInfluencerRepository,
        IInfluencerRepository influencerRepository,
        IConfiguration configuration)
    {
        _clientRepository = clientRepository;
        _clientInfluencerRepository = clientInfluencerRepository;
        _influencerRepository = influencerRepository;
        _configuration = configuration;
    }


    public async Task<List<ClientResponseModel>> GetAllAsync()
    {
        var clients = await _clientRepository.GetAllAsync();
        return clients.Select(ClientMapper.MapToResponseModel).ToList();
    }

    public async Task<ClientResponseModel> GetByIdAsync(int id)
    {
        var client = await _clientRepository.GetByIdAsync(id);
        if (client == null)
        {
            throw new ArgumentNullException();
        }
        
        return ClientMapper.MapToResponseModel(client);
    }

    public async Task CreateAsync(CreateClientModel model)
    {
        var user = await _clientRepository.GetByEmailAsync(model.Email);
        if (user != null && user.Email == model.Email)
        {
            throw new RegisterException("user with this email already registered ", "Invalid email.");
        }

        model.Password = HashPassword(model.Password);
        await _clientRepository.CreateAsync(ClientMapper.MapToCreateClientModel(model));
    }

    public async Task<bool> UpdateAsync(int id, UpdateClientModel model)
    {
        if (model == null)
        {
            throw new ArgumentNullException(nameof(model));
        }

        var client = await _clientRepository.GetByIdAsync(id);
        if (client == null)
        {
            return false;
        }

        ApplyClientSettings(client, model);
        await _clientRepository.UpdateAsync(client);
        return true;
    }

    public async Task<List<InfluencerResponseModel>> GetInfluencersByClientIdAsync(int clientId)
    {
        var influencers = await _influencerRepository.GetByClientIdAsync(clientId);
        var scores = await _influencerRepository.GetLatestScoresByInfluencerIdsAsync(
            influencers.Select(x => x.Id));
        var scoresByInfluencerId = scores.ToDictionary(x => x.InfluencerId);

        return influencers
            .Select(influencer => InfluencerMapper.MapToResponseModel(
                influencer,
                scoresByInfluencerId.GetValueOrDefault(influencer.Id)))
            .ToList();
    }

    public async Task<string> LoginAsync(LoginClientModel model)
    {
        if (model == null)
        {
            throw new ArgumentNullException(nameof(model));
        }

        var user = await _clientRepository.GetByEmailAsync(model.Email);
        if (user == null || !BCrypt.Net.BCrypt.Verify(model.Password, user.Password))
        {
            throw new LoginException("invalid_credentials", "Invalid email or password.");
        }

        return GetAccessToken(user.Id, user.Email);
    }

    private string HashPassword(string password)
    {
        try
        {
            return BCrypt.Net.BCrypt.HashPassword(password, BCrypt.Net.BCrypt.GenerateSalt(12));
        }
        catch (Exception)
        {
            throw new PasswordHashingException("failed_to_hash", "Failed to hash client password.");
        }
    }

    private static void ApplyClientSettings(
        Data.Entities.Client client,
        UpdateClientModel model)
    {
        if (!string.IsNullOrWhiteSpace(model.Brand))
        {
            client.Brand = model.Brand;
        }

        if (!string.IsNullOrWhiteSpace(model.Email))
        {
            client.Email = model.Email;
        }
    }

    private string GetAccessToken(int userId, string email)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.Email, email),
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        };

        var jwt = new JwtSecurityToken(
            issuer: _configuration["Jwt:Issuer"],
            audience: _configuration["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddDays(60),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_configuration["Jwt:Key"]!)),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    public async Task DeleteAsync(int id)
    {
        var client = await _clientRepository.GetByIdAsync(id);
        if (client == null)
        {
            return;
        }

        var influencers = await _influencerRepository.GetByClientIdAsync(id);
        await _clientRepository.DeleteAsync(id);

        foreach (var influencer in influencers.DistinctBy(x => x.Id))
        {
            var stillUsedByAnyClient = await _clientInfluencerRepository.ExistsByInfluencerIdAsync(influencer.Id);
            if (stillUsedByAnyClient)
            {
                continue;
            }

            await _influencerRepository.DeleteScoresByInfluencerIdAsync(influencer.Id);
            await _influencerRepository.DeleteAsync(influencer);
        }
    }
}