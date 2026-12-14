namespace ClashSmartWatchdog;

internal static class PresetNodeRanking
{
    internal static double GamingCost(NodeStats node, bool fresh) =>
        (fresh ? node.LastLatency : node.EwmaLatency) + 2 * (node.TotalSuccess < 2 ? 20 : node.JitterEwma);

    internal static (double Primary, double Tie)? Rank(string preset, NodeStats node, bool fresh,
        IReadOnlyDictionary<string, double>? freshSpeeds = null, DateTime oldestSpeedSample = default)
    {
        double latency = fresh ? node.LastLatency : node.EwmaLatency;
        return preset switch
        {
            "Latency" => latency > 0 ? (-latency, 0) : null,
            "Gaming" => latency > 0 ? (-GamingCost(node, fresh), 0) : null,
            "Speed" when fresh => freshSpeeds?.TryGetValue(node.Name, out var speed) == true && speed > 0
                ? (speed, 0) : null,
            "Speed" => node.SpeedEwmaMbps > 0 && !string.IsNullOrEmpty(node.TrustedSpeedEndpoint) &&
                node.TrustedSpeedUtc != default && node.TrustedSpeedUtc >= oldestSpeedSample
                ? (node.SpeedEwmaMbps, 0) : null,
            "Stability" => (node.Reliability, -node.JitterEwma),
            _ => (node.Score, 0)
        };
    }

    internal static bool MeetsMargin(string preset, PresetConfig config,
        (double Primary, double Tie) current, (double Primary, double Tie) target)
    {
        double gain = target.Primary - current.Primary;
        return preset switch
        {
            "Latency" or "Gaming" => gain >= 5,
            "Speed" => target.Primary >= current.Primary * 1.10,
            "Stability" => gain >= .01 || gain >= 0 && target.Tie - current.Tie >= 5,
            _ => gain >= config.ScoreImproveMin
        };
    }

    internal static string RequiredMargin(string preset, PresetConfig config) => preset switch
    {
        "Latency" => "пинг ниже хотя бы на 5 мс",
        "Gaming" => "пинг с учётом джиттера ниже хотя бы на 5 мс",
        "Speed" => "скорость выше хотя бы на 10%",
        "Stability" => "надёжность выше на 1 п. п. или джиттер ниже на 5 мс при равной или лучшей надёжности",
        _ => $"оценка выше хотя бы на {config.ScoreImproveMin:0.0}"
    };
}
