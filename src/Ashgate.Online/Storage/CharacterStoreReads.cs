using Ashgate.BackendClient;
using Ashgate.Online.Characters;

namespace Ashgate.Online.Storage;

/// <summary>A read of all three parts of a character: <see cref="Reads"/> at one version, or why not.</summary>
public sealed record CharacterReadOutcome(CharacterReads? Reads, BackendFailure Failure, string? Message)
{
    public bool IsOk => Reads is not null;
}

public static class CharacterStoreReads
{
    /// <summary>Reads before giving up on reads that keep coming from different versions (a write landed between them).</summary>
    public const int DefaultAttempts = 3;

    /// <summary>
    /// Reads the character, its skills and its items, and reads all three again while they carry different versions (a
    /// write landed between them), at most <paramref name="attempts"/> times. The first failed read ends it with that read's
    /// failure; versions that still differ after the last attempt end it with <see cref="BackendFailure.Conflict"/>.
    /// </summary>
    public static async Task<CharacterReadOutcome> ReadAllAsync(this ICharacterStore store, Guid id, int attempts = DefaultAttempts,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        attempts = Math.Max(1, attempts);
        for (var attempt = 1; ; attempt++)
        {
            var character = await store.GetCharacterAsync(id, ct).ConfigureAwait(false);
            if (!character.IsOk) return Failed(character, "character");
            var skills = await store.GetSkillsAsync(id, ct).ConfigureAwait(false);
            if (!skills.IsOk) return Failed(skills, "skills");
            var items = await store.GetItemsAsync(id, ct).ConfigureAwait(false);
            if (!items.IsOk) return Failed(items, "items");
            var (c, s, i) = (character.Value!, skills.Value!, items.Value!);
            if (c.Version == s.Version && c.Version == i.Version) return new CharacterReadOutcome(new CharacterReads(c, s, i), BackendFailure.None, null);
            if (attempt >= attempts)
            {
                return new CharacterReadOutcome(null, BackendFailure.Conflict,
                    $"character {id}: the reads kept coming from different versions ({c.Version}, {s.Version}, {i.Version}) after {attempts} tries");
            }
        }

        CharacterReadOutcome Failed(BackendResult result, string part) =>
            new(null, result.Failure, $"character {id}: the {part} read failed: {result}");
    }
}
