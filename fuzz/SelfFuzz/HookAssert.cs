using System.Collections;
using System.Runtime.ExceptionServices;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>Compares a hook with the method it replaces in the instrumented code.</summary>
internal static class HookAssert
{
    /// <summary>The hook, called with its site, must return what the method returns, or throw the same exception.</summary>
    public static void Same<T>(string name, Func<T> method, Func<int, T> hook)
    {
        // With an empty table: a hook does nothing more than the method once the slot of its site is full
        CmpLogTable.Reset();
        var (expected, expectedException) = Run(method);
        var (actual, actualException) = Run(() => hook(0));
        if (expectedException?.GetType() != actualException?.GetType() || expectedException?.Message != actualException?.Message)
        {
            if (actualException is not null)
                ExceptionDispatchInfo.Throw(actualException);

            throw new InvalidOperationException($"{name} doesn't throw {expectedException}");
        }

        if (!StructuralComparisons.StructuralEqualityComparer.Equals(expected, actual))
            throw new InvalidOperationException($"{name} returns {actual} instead of {expected}");
    }

    private static (T? Result, Exception? Exception) Run<T>(Func<T> function)
    {
        try
        {
            return (function(), null);
        }
        catch (Exception ex)
        {
            return (default, ex);
        }
    }
}
