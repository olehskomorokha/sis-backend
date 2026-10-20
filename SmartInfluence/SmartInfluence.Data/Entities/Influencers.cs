using System.Diagnostics.CodeAnalysis;

namespace SmartInfluence.Data.Entities;

public class Influencers
{
    public int Id { get; set; }
    public string InfluencerId { get; set; } = null!;
    public string ChannelName { get; set; } = null!;
    public string ChannelUrl { get; set; } = null!;
    public string Platform { get; set; } = null!;
    public string Description { get; set; } = null!;
    public string? Country { get; set; }
    public string? Lenguage { get; set; }
    public string AvatarUrl { get; set; } = null!;
    public int FollowersCount { get; set; }
}