using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Hosting;

/// <summary>The logger bridge and the trace the model definition already has, both fed (card P1.F9.3b).</summary>
/// <remarks>
/// The model's guard (<c>SpoTraceSink</c>) wraps this whole trace. The logger bridge runs first and never throws; an exception of
/// the definition's trace then reaches the guard as one exception of this trace, and its type is reported to both, as before.
/// </remarks>
internal sealed class SpoTraceFanOut(ISpoTrace logger, ISpoTrace other) : ISpoTrace
{
    public bool IsActive => logger.IsActive | other.IsActive;

    public void CommandStart(SpoTraceCommand command)
    {
        if (logger.IsActive)
            logger.CommandStart(command);
        if (other.IsActive)
            other.CommandStart(command);
    }

    public void FirstRow(SpoTraceCommand command)
    {
        if (logger.IsActive)
            logger.FirstRow(command);
        if (other.IsActive)
            other.FirstRow(command);
    }

    public void CommandFinish(SpoTraceCommand command)
    {
        if (logger.IsActive)
            logger.CommandFinish(command);
        if (other.IsActive)
            other.CommandFinish(command);
    }

    public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
    {
        if (logger.IsActive)
            logger.Error(id, command, exception);
        if (other.IsActive)
            other.Error(id, command, exception);
    }

    public void Commit(SpoTraceEvent id, SpoTraceCommit commit)
    {
        if (logger.IsActive)
            logger.Commit(id, commit);
        if (other.IsActive)
            other.Commit(id, commit);
    }

    public void Message(SpoTraceEvent id, string message)
    {
        if (logger.IsActive)
            logger.Message(id, message);
        if (other.IsActive)
            other.Message(id, message);
    }
}
