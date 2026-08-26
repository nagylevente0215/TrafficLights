// System.Private.CoreLib, Version=6.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e

namespace System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
internal sealed class CallerArgumentExpressionAttribute : Attribute
{
    public string ParameterName { get; }

    public CallerArgumentExpressionAttribute(string parameterName)
    {
        ParameterName = parameterName;
    }
}

// V442.41 (Logging-Clean-up): Polyfill fuer den C#-10-Interpolated-String-Handler (net48 hat den Typ
// nicht; der Compiler sucht ihn per Name — Muster wie CallerArgumentExpressionAttribute oben).
// Nutzer: C2VM.TrafficToolEssentials.DebugLogHandler (Mod.LogDebug ohne String-Bau bei Debug AUS).
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
internal sealed class InterpolatedStringHandlerAttribute : Attribute
{
}
