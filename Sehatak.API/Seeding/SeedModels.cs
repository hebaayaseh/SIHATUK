namespace Sehatak.API.Seeding;

public sealed class SeededCenter
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Slug { get; init; } = "";
    public int Index { get; init; }          // 1-based
    public bool QueueMode { get; init; }
    public bool Prepay { get; init; }
    public decimal PrepayAmount { get; init; }
    public string City { get; init; } = "";
}
