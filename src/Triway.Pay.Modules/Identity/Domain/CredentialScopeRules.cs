namespace Triway.Pay.Modules.Identity.Domain;

/// <summary>Anti-escalada: uma credencial emitida por outra só recebe escopos que o emissor já tem.</summary>
public static class CredentialScopeRules
{
    public const int MaxRequested = 32;

    /// <summary>
    /// Aceita só escopos conhecidos, sem "ops:", presentes no emissor (credentials:manage incluso, pois o emissor
    /// só chega aqui se o tem). Falha, sem detalhar o motivo, para lista nula, vazia ou grande demais.
    /// </summary>
    public static bool TryDelegate(IEnumerable<string>? requested, IReadOnlySet<string> callerScopes, out string[] scopes)
    {
        scopes = [];
        if (requested is null)
            return false;

        var list = requested.Take(MaxRequested + 1).ToArray();
        if (list.Length is 0 or > MaxRequested ||
            list.Any(scope => scope is null || !Scopes.IsKnown(scope) ||
                scope.StartsWith("ops:", StringComparison.Ordinal) || !callerScopes.Contains(scope)))
            return false;

        scopes = list.Distinct(StringComparer.Ordinal).ToArray();
        return true;
    }
}
