using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartInfluence.Services.Exceptions;
using SmartInfluence.Services.Interfaces;
using SmartInfluence.Services.Models;

namespace SmartInfluence.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class InfluencerController : ControllerBase
{
    private readonly IInfluencerService _influencerService;

    public InfluencerController(IInfluencerService influencerService)
    {
        _influencerService = influencerService;
    }

    [Authorize]
    [HttpGet("clientInfluencers/{clientId:int}")]
    public async Task<ActionResult<List<InfluencerResponseModel>>> GetByClientIdAsync(int clientId)
    {
        return Ok(await _influencerService.GetByClientIdAsync(clientId));
    }

    [HttpGet]
    public async Task<ActionResult<List<InfluencerResponseModel>>> GetAllAsync()
    {
        return Ok(await _influencerService.GetAllAsync());
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<InfluencerResponseModel>> GetByIdAsync(int id)
    {
        return Ok(await _influencerService.GetByIdAsync(id));
    }

    [Authorize]
    [HttpPost("recommendations")]
    public async Task<ActionResult<ElasticInfluencerRecommendationResponseModel>> RecommendAsync([FromBody] InfluencerRecommendationFiltersModel request, CancellationToken cancellationToken)
    {
        return Ok(await _influencerService.RecommendAsync(request, cancellationToken));
    }

    [Authorize]
    [HttpPost("add-influencer/{clientId}")]
    public async Task<ActionResult<InfluencerResponseModel>> SaveRecommendedAsync([FromBody] RecommendedChannelModel request, int clientId)
    {
        var influencer = await _influencerService.SaveRecommendedAsync(request, clientId);
        return CreatedAtAction("GetById", new { id = influencer.Id }, influencer);
    }
}