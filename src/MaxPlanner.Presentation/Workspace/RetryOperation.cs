using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Common;
using MaxPlanner.Domain.Common;

namespace MaxPlanner.Presentation.Workspace;

/// <summary>
/// T-05: the operation of a save whose outcome is unknown, kept with the draft it sent. Only a retry of that same draft
/// reuses it: the ledger answers a repeated operation with the first result, so a changed draft sent under it would be
/// reported as saved and lost. A changed draft gets a new operation; if the first save did commit, the use case then
/// refuses it (a revision or stamp conflict, or the preallocated ID already exists).
/// </summary>
/// <remarks>A draft is any value whose <see cref="object.Equals(object)"/> compares what the command would send.</remarks>
internal sealed class RetryOperation
{
    private (OperationId Operation, object Draft)? _unknown;

    /// <summary>A save has an unknown outcome that no later run settled.</summary>
    public bool IsPending => _unknown is not null;

    /// <summary>The request with the operation this draft must run under.</summary>
    public CommandRequest<T> Prepare<T>(CommandRequest<T> request, object draft)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(draft);
        var isRetry = _unknown is { } unknown && unknown.Draft.Equals(draft);
        return request with
        {
            Operation = isRetry ? _unknown!.Value.Operation : null,
            FollowsUnknownOutcome = IsPending && !isRetry,
        };
    }

    /// <summary>
    /// Keeps what the next attempt needs. A run that sent nothing, or a refused run of another draft, says nothing about
    /// the unknown outcome, so that stays.
    /// </summary>
    public void Record<T>(CommandRun<T> run, object draft)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(draft);
        if (run.RetryOperation is { } retry)
        {
            _unknown = (retry, draft);
        }
        else if (run.IsSuccess || (run.Operation is { } sent && _unknown?.Operation == sent))
        {
            _unknown = null;
        }
    }

    /// <summary>The draft moved to the record as it is now, so the earlier outcome no longer matters.</summary>
    public void Clear() => _unknown = null;

    /// <summary>
    /// The record's preallocated ID already exists: an earlier save of this new record did commit. Nothing else can use
    /// that ID, so the caller says so instead of showing an invalid ID.
    /// </summary>
    public static bool IsAlreadyCreated(AppError? error) =>
        error is ValidationFailedError { Errors: [{ Code: DomainErrorCodes.DuplicateKey, Field: "Id" }, ..] };
}
