using System.Collections.Generic;

namespace NodeAudioRepeater.Core.Graph;

public sealed record GraphValidationError(string TargetId, string Message);

public sealed record GraphValidationWarning(string TargetId, string Message);

public sealed class GraphValidationResult
{
    public bool IsValid => Errors.Count == 0;
    public IReadOnlyList<GraphValidationError> Errors { get; }
    public IReadOnlyList<GraphValidationWarning> Warnings { get; }

    public GraphValidationResult(
        IReadOnlyList<GraphValidationError>? errors = null,
        IReadOnlyList<GraphValidationWarning>? warnings = null)
    {
        Errors = errors ?? [];
        Warnings = warnings ?? [];
    }

    public static GraphValidationResult Success() => new([], []);
}
