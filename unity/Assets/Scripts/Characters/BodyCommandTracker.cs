#nullable disable
using System;
using Serene.Shared.Contract;

namespace Serene.Characters
{
    public sealed class BodyCommandResult
    {
        public BodyCommandResult(string commandId, string correlationId, string status, string reason, string furnitureId)
        {
            CommandId = commandId;
            CorrelationId = correlationId;
            Status = status;
            Reason = reason;
            FurnitureId = furnitureId;
        }

        public string CommandId { get; }
        public string CorrelationId { get; }
        public string Status { get; }
        public string Reason { get; }
        public string FurnitureId { get; }
    }

    // Guarantees that each accepted body command emits exactly one terminal result
    // (completed, cancelled, or failed) and supersedes any previous active command first.
    public sealed class BodyCommandTracker
    {
        private readonly Action<BodyCommandResult> emit;
        private int activeToken;
        private string activeCommandId;
        private string activeCorrelationId;
        private string activeFurnitureId;
        private bool activeIsAgent;

        public BodyCommandTracker(Action<BodyCommandResult> emit)
        {
            this.emit = emit ?? throw new ArgumentNullException(nameof(emit));
        }

        public bool HasActive => activeCommandId != null;
        public bool ActiveIsAgent => activeCommandId != null && activeIsAgent;
        public string ActiveCommandId => activeCommandId;

        public void FailImmediate(string commandId, string correlationId, string reason)
        {
            emit(new BodyCommandResult(commandId, correlationId, ResultStatus.Failed, reason, null));
        }

        public int Begin(string commandId, string correlationId, bool isAgent, string furnitureId = null)
        {
            if (activeCommandId != null)
            {
                Cancel(activeToken, ResultReasons.Superseded);
            }

            activeToken++;
            activeCommandId = commandId;
            activeCorrelationId = correlationId;
            activeFurnitureId = furnitureId;
            activeIsAgent = isAgent;
            int token = activeToken;

            emit(new BodyCommandResult(commandId, correlationId, ResultStatus.Accepted, null, furnitureId));
            return token;
        }

        public bool Complete(int token)
        {
            return TryFinish(token, ResultStatus.Completed, null);
        }

        public bool Cancel(int token, string reason)
        {
            return TryFinish(token, ResultStatus.Cancelled, reason);
        }

        public bool Fail(int token, string reason)
        {
            return TryFinish(token, ResultStatus.Failed, reason);
        }

        public bool CancelActive(string reason)
        {
            if (activeCommandId == null) return false;
            return Cancel(activeToken, reason);
        }

        public bool CancelActiveIfAgent(string reason)
        {
            if (!ActiveIsAgent) return false;
            return Cancel(activeToken, reason);
        }

        public void Reset()
        {
            activeCommandId = null;
            activeCorrelationId = null;
            activeFurnitureId = null;
            activeIsAgent = false;
        }

        private bool TryFinish(int token, string status, string reason)
        {
            if (activeCommandId == null || token != activeToken) return false;

            string commandId = activeCommandId;
            string correlationId = activeCorrelationId;
            string furnitureId = activeFurnitureId;
            Reset();

            emit(new BodyCommandResult(commandId, correlationId, status, reason, furnitureId));
            return true;
        }
    }
}
