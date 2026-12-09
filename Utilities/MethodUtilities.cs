using System;

namespace Twisty.Utilities;

/// <summary>
/// Utilities for working with methods.
/// </summary>
public static class MethodUtilities
{
    /// <summary>
    /// Runs <paramref name="method"/> and returns true if it completed without throwing.
    /// Any exception is logged (not rethrown).
    /// </summary>
    public static bool Attempt(Action method)
    {
        try
        {
            method();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex.ToString());
            return false;
        }
    }
}
