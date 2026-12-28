namespace TrustStar.Models.ModuleOptimizer
{
    public sealed class ModuleInventorySnapshot
    {
        public IReadOnlyList<GameModule> Modules { get; init; } = Array.Empty<GameModule>();
        public byte[] RawVData { get; init; } = Array.Empty<byte>();
        public DateTime UpdatedAt { get; init; } = DateTime.Now;
        public string Source { get; init; } = string.Empty;
    }
}