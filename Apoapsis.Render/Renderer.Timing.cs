using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Temps GPU de chaque image : deux horodatages Vulkan (début et fin du tampon de commandes) par
/// emplacement d'image en vol, relus quand l'emplacement revient (sa barrière passée).
/// </summary>
public unsafe sealed partial class Renderer
{
    private VkQueryPool _timestamps;
    private bool _timing;
    private double _timestampPeriod;
    private readonly bool[] _timed = new bool[8];

    /// <summary>Temps GPU de la dernière image mesurée (ms), NaN sans horodatages.</summary>
    public double GpuMilliseconds { get; private set; } = double.NaN;

    private void CreateTimestamps()
    {
        var limits = _physicalDevice.GetProperties().Limits;
        if (!(bool)limits.TimestampComputeAndGraphics || limits.TimestampPeriod <= 0f)
            return;
        _timestampPeriod = limits.TimestampPeriod;
        _timestamps = _device.CreateQueryPool(new VkQueryPoolCreateInfo
        {
            QueryType = VkQueryType.Timestamp,
            QueryCount = FramesInFlight * 2,
        }, null);
        _timing = true;
    }

    /// <summary>Après la barrière de l'emplacement : relit le temps de l'image qu'il portait.</summary>
    private void ReadTimestamps(int slot)
    {
        if (!_timing || !_timed[slot])
            return;
        var ticks = stackalloc ulong[2];
        var result = _device.GetQueryPoolResults(_timestamps, slot * 2, 2, new ReadOnlySpan<byte>(ticks, 16), (ByteSize64)8,
            VkQueryResultFlags._64Bit);
        if (result == VkResult.Success && ticks[1] >= ticks[0])
            GpuMilliseconds = (ticks[1] - ticks[0]) * _timestampPeriod / 1e6;
    }

    private void BeginTimestamps(CommandBuffer cb, int slot)
    {
        if (!_timing)
            return;
        cb.ResetQueryPool(_timestamps, slot * 2, 2);
        cb.WriteTimestamp(VkPipelineStageFlags.TopOfPipeBit, _timestamps, slot * 2);
    }

    private void EndTimestamps(CommandBuffer cb, int slot)
    {
        if (!_timing)
            return;
        cb.WriteTimestamp(VkPipelineStageFlags.BottomOfPipeBit, _timestamps, slot * 2 + 1);
        _timed[slot] = true;
    }

    private void DestroyTimestamps()
    {
        if (_timing)
            _device.DestroyQueryPool(_timestamps, null);
        _timing = false;
    }
}
