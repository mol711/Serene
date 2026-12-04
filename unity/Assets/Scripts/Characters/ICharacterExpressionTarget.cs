using System;

// Implement this on a MonoBehaviour to bind the runtime pipe to VRM, blend shapes or another character system.
// Expression names are the contract's values (Serene.Shared.Contract.Expressions).
public interface ICharacterExpressionTarget
{
    string CurrentExpression { get; }

    // Raised on the main thread whenever CurrentExpression changes, including the automatic return to neutral.
    event Action ExpressionChanged;

    // durationMs: return to neutral after this long; null or 0 keeps the expression until it is changed.
    bool TrySetExpression(string expression, int? durationMs);
}
