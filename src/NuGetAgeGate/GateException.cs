namespace NuGetAgeGate;

/// <summary>The gate could not finish the check. The build must fail, because "unknown" is not "safe".</summary>
public sealed class GateException(string message, Exception? inner = null) : Exception(message, inner);
