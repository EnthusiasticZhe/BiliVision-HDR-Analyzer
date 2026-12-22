using System.Text.Json.Serialization;
using BiliVision.Core.Auth;
using BiliVision.Core.Settings;

namespace BiliVision.Core.Models;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SessionSnapshot))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(DisplayProfile))]
[JsonSerializable(typeof(Dictionary<string, DisplayProfile>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(PlayUrlResult))]
[JsonSerializable(typeof(DashVideoStream))]
[JsonSerializable(typeof(DashAudioStream))]
[JsonSerializable(typeof(VideoCardItem))]
[JsonSerializable(typeof(List<VideoCardItem>))]
[JsonSerializable(typeof(UserNavInfo))]
public partial class BiliJsonContext : JsonSerializerContext
{
}
