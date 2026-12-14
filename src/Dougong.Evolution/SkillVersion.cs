namespace Dougong.Evolution;

/// <summary>A content-addressed UTF-8 SKILL.md snapshot. The store verifies all fields on reads.</summary>
/// <param name="Name">The declared kebab-case Skill name.</param>
/// <param name="ContentHash">Uppercase SHA-256 of the exact stored UTF-8 bytes.</param>
/// <param name="ByteLength">Length of those bytes.</param>
public sealed record SkillVersion(string Name, string ContentHash, int ByteLength);

/// <summary>The atomically published activation state for one Skill.</summary>
/// <param name="Revision">Monotonic revision used for optimistic concurrency; absent state has revision zero.</param>
/// <param name="Version">Version used for new session bindings.</param>
/// <param name="PreviousVersion">The last active version, or null before the first change.</param>
/// <param name="Reason">Host-supplied explanation of the explicit change.</param>
/// <param name="ChangedAt">UTC time of the change.</param>
public sealed record SkillActivation(long Revision, SkillVersion Version, SkillVersion? PreviousVersion,
    string Reason, DateTimeOffset ChangedAt);

/// <summary>A durable session binding, independent of subsequent activation changes.</summary>
/// <param name="SessionId">The host's stable session identifier.</param>
/// <param name="Version">The exact version pinned when the binding was created.</param>
/// <param name="ActivationRevision">Activation revision observed when first bound.</param>
public sealed record SkillSessionBinding(string SessionId, SkillVersion Version, long ActivationRevision);
