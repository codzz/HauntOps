namespace Shipping;

public sealed record Rate(string Service, decimal Price, int? Days = null);
