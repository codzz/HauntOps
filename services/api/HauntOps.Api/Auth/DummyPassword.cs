using HauntOps.Domain;
using Microsoft.AspNetCore.Identity;

namespace HauntOps.Api.Auth;

/// <summary>
/// The hash of a random password nobody knows. Sign-in checks against it when there is no account or no password, which
/// takes as long as checking a real one. Made once, with the same hasher as real passwords, so the cost always matches.
/// </summary>
public sealed class DummyPassword(IPasswordHasher<User> hasher)
{
    public string Hash { get; } = hasher.HashPassword(new User(), Guid.NewGuid().ToString("N"));
}
