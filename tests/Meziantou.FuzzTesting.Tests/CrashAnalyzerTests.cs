using Meziantou.FuzzTesting.Engine;

namespace Meziantou.FuzzTesting.Tests;

public sealed class CrashAnalyzerTests
{
    [Theory]
    [InlineData("at Foo.Bar.Baz(Int32 value) in C:\\src\\file.cs:line 12", "Foo.Bar.Baz")]
    [InlineData("at Foo.Bar.Baz()", "Foo.Bar.Baz")]
    [InlineData("at Foo.Bar`1[[System.Int32, System.Private.CoreLib]].Baz(Int32)", "Foo.Bar`1.Baz")]
    [InlineData("at Foo.Bar.<Method>g__Local|0_0(Int32)", "Foo.Bar.<Method>g__Local|0_0")]
    [InlineData("--- End of stack trace from previous location ---", null)]
    [InlineData("System.Exception: message", null)]
    public void NormalizeFrame(string line, string? expected)
    {
        Assert.Equal(expected, CrashAnalyzer.NormalizeFrame(line));
    }

    [Fact]
    public void ExceptionFrames_UseInnermostExceptionAndSkipInfrastructure()
    {
        var stack = """
            System.InvalidOperationException: outer
             ---> System.FormatException: inner
               at Lib.Parser.ParseNumber(String s) in C:\src\Parser.cs:line 10
               at Lib.Parser.Parse(String s) in C:\src\Parser.cs:line 5
               --- End of inner exception stack trace ---
               at Lib.Parser.Wrap(String s)
               at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.Invoke(FuzzInput input)
            """;
        Assert.Equal(["Lib.Parser.ParseNumber", "Lib.Parser.Parse"], CrashAnalyzer.GetExceptionFrames(stack));
    }

    [Fact]
    public void ExceptionFrames_SkipAsyncInfrastructure()
    {
        var stack = """
            System.Exception: boom
               at Lib.Async.RunAsync() in C:\src\Async.cs:line 10
            --- End of stack trace from previous location ---
               at System.Runtime.CompilerServices.TaskAwaiter.ThrowForNonSuccess(Task task)
               at Lib.Async.Caller()
               at DynamicClass.FuzzTarget_Async(Object[], FuzzInput)
            """;
        Assert.Equal(["Lib.Async.RunAsync", "Lib.Async.Caller"], CrashAnalyzer.GetExceptionFrames(stack));
    }

    [Fact]
    public void RemoveFuzzerFrames_Agent()
    {
        var stack = """
            System.IndexOutOfRangeException: Index was outside the bounds of the array.
               at Lib.Parser.Parse(String text) in /src/Parser.cs:line 65
               at Targets.Planted(String text) in /src/Targets.cs:line 12
               at FuzzTarget_Planted(Object[], FuzzInput)
               at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.Invoke(FuzzInput input) in /_/src/Meziantou.FuzzTesting.Core/FuzzTargetInvoker.cs:line 100
               at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.InvokeAndWait(FuzzInput input) in /_/src/Meziantou.FuzzTesting.Core/FuzzTargetInvoker.cs:line 106
               at Meziantou.FuzzTesting.Agent.AgentHost.RunOne(ExecutionReport report) in /_/src/Meziantou.FuzzTesting.Agent/AgentHost.cs:line 197
            """;
        Assert.Equal("""
            System.IndexOutOfRangeException: Index was outside the bounds of the array.
               at Lib.Parser.Parse(String text) in /src/Parser.cs:line 65
               at Targets.Planted(String text) in /src/Targets.cs:line 12
            """, CrashAnalyzer.RemoveFuzzerFrames(stack));
    }

    [Fact]
    public void RemoveFuzzerFrames_CrLf()
    {
        var stack = "System.Exception: boom\r\n   at Lib.A()\r\n   at DynamicClass.FuzzTarget_A(Object[], FuzzInput)\r\n   at Meziantou.FuzzTesting.Engine.InProcessExecutor.Run(ReadOnlySpan`1 data)";
        Assert.Equal("System.Exception: boom\r\n   at Lib.A()", CrashAnalyzer.RemoveFuzzerFrames(stack));
        Assert.Equal("System.Exception: boom\r\n   at Lib.A()\r\n", CrashAnalyzer.RemoveFuzzerFrames(stack + "\r\n"));
    }

    [Fact]
    public void RemoveFuzzerFrames_Async()
    {
        var stack = """
            System.Exception: boom
               at Lib.Async.RunAsync() in C:\src\Async.cs:line 10
            --- End of stack trace from previous location ---
               at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.InvokeAndWait(FuzzInput input)
               at Meziantou.FuzzTesting.Xunit.FuzzRegressionCase.RunInProcess(FuzzTargetDescriptor target, Byte[] input)
            """;
        Assert.Equal("""
            System.Exception: boom
               at Lib.Async.RunAsync() in C:\src\Async.cs:line 10
            """, CrashAnalyzer.RemoveFuzzerFrames(stack));
    }

    [Fact]
    public void RemoveFuzzerFrames_KeepsInnerExceptionsAndOtherLines()
    {
        var stack = """
            Unhandled exception. System.InvalidOperationException: outer
             ---> System.FormatException: inner
               at Lib.Parser.ParseNumber(String s)
               --- End of inner exception stack trace ---
               at Lib.Parser.Wrap(String s)
               at FuzzTarget_Wrap(Object[], FuzzInput)
               at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.Invoke(FuzzInput input)
            Output of the target
            """;
        Assert.Equal("""
            Unhandled exception. System.InvalidOperationException: outer
             ---> System.FormatException: inner
               at Lib.Parser.ParseNumber(String s)
               --- End of inner exception stack trace ---
               at Lib.Parser.Wrap(String s)
            Output of the target
            """, CrashAnalyzer.RemoveFuzzerFrames(stack));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("System.Exception: boom\n   at Lib.A()")]
    public void RemoveFuzzerFrames_Unchanged(string? stack)
    {
        Assert.Same(stack, CrashAnalyzer.RemoveFuzzerFrames(stack));
    }

    [Fact]
    public void RemoveFuzzerFrames_GenericCall()
    {
        // The frames of the generic calls of the invoker, as an exception prints them and as the runtime prints them on a stack overflow
        var exception = "System.Exception: boom\n   at Lib.A(ReadOnlySpan`1 data)\n   at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.VoidCall`1.Invoke(FuzzInput input)\n   at Meziantou.FuzzTesting.Agent.AgentHost.RunOne()";
        Assert.Equal("System.Exception: boom\n   at Lib.A(ReadOnlySpan`1 data)", CrashAnalyzer.RemoveFuzzerFrames(exception));

        var stackOverflow = "Stack overflow.\n   at Lib.A(System.ReadOnlySpan`1<Byte>)\n   at Meziantou.FuzzTesting.Core.FuzzTargetInvoker+VoidCall`1[[System.ReadOnlySpan`1[[System.Byte, System.Private.CoreLib]], System.Private.CoreLib]].Invoke(Meziantou.FuzzTesting.FuzzInput)\n   at Meziantou.FuzzTesting.Agent.AgentHost.RunOne()";
        Assert.Equal("Stack overflow.\n   at Lib.A(System.ReadOnlySpan`1<Byte>)", CrashAnalyzer.RemoveFuzzerFrames(stackOverflow));
    }

    [Fact]
    public void RemoveFuzzerFrames_ThrownByTheInvoker_KeepsItsFrame()
    {
        var stack = "System.Exception: thrown by the invoker\n   at FuzzTarget_A(Object[], FuzzInput)\n   at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.Invoke(FuzzInput input)";
        Assert.Equal("System.Exception: thrown by the invoker\n   at FuzzTarget_A(Object[], FuzzInput)", CrashAnalyzer.RemoveFuzzerFrames(stack));
    }

    [Fact]
    public void FromException_RemovesFuzzerFrames_HashUnchanged()
    {
        var withFuzzerFrames = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "boom", "System.Exception: boom\n   at Lib.A()\n   at Lib.B()\n   at FuzzTarget_B(Object[], FuzzInput)\n   at Meziantou.FuzzTesting.Agent.AgentHost.RunOne()");
        var withoutFuzzerFrames = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "boom", "System.Exception: boom\n   at Lib.A()\n   at Lib.B()");
        Assert.Equal("System.Exception: boom\n   at Lib.A()\n   at Lib.B()", withFuzzerFrames.StackTrace);
        Assert.Equal(["Lib.A", "Lib.B"], withFuzzerFrames.Frames);
        Assert.Equal(withoutFuzzerFrames.Hash, withFuzzerFrames.Hash);

        // The hash of the crash files saved before the fuzzer frames were removed from the stack trace
        Assert.Equal("f6f0e253da1e96b2", withFuzzerFrames.Hash);
    }

    [Fact]
    public void FailFast_RemovesFuzzerFrames()
    {
        var output = "Process terminated. boom\n   at System.Environment.FailFast(String message)\n   at Lib.A()\n   at FuzzTarget_A(Object[], FuzzInput)\n   at Meziantou.FuzzTesting.Agent.AgentHost.RunOne()\n   at Meziantou.FuzzTesting.Agent.Program.Main(String[] args)";
        var crash = CrashAnalyzer.FromProcessExit(134, output);
        Assert.Equal(CrashKind.FailFast, crash.Kind);
        Assert.Equal("Process terminated. boom\n   at System.Environment.FailFast(String message)\n   at Lib.A()", crash.StackTrace);
        Assert.Equal(crash.StackTrace, crash.Output);
        Assert.Equal(["System.Environment.FailFast", "Lib.A"], crash.Frames);
    }

    [Fact]
    public void SameFramesDifferentLines_SameHash()
    {
        var a = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "a", "System.Exception: a\n   at Lib.A() in a.cs:line 1\n   at Lib.B() in a.cs:line 2");
        var b = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "b", "System.Exception: b\n   at Lib.A() in a.cs:line 10\n   at Lib.B() in a.cs:line 20");
        var c = CrashAnalyzer.FromException(CrashKind.Exception, "System.ArgumentException", "b", "System.Exception: b\n   at Lib.A() in a.cs:line 10\n   at Lib.B() in a.cs:line 20");
        var d = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "b", "System.Exception: b\n   at Lib.C()\n   at Lib.B()");
        Assert.Equal(a.Hash, b.Hash);
        Assert.NotEqual(a.Hash, c.Hash);
        Assert.NotEqual(a.Hash, d.Hash);
        Assert.Equal(16, a.Hash.Length);
    }

    [Fact]
    public void CrashesInTheCodeOfTheFuzzer_DifferentHashes()
    {
        // The fuzzer fuzzes its own code (fuzz/SelfFuzz)
        const string Tail = "\n   at SelfFuzz.Targets.Run(String text)\n   at Meziantou.FuzzTesting.Core.FuzzTargetInvoker.Invoke(FuzzInput input)\n   at Meziantou.FuzzTesting.Agent.AgentHost.RunOne()";
        var solver = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "a", "System.Exception: a\n   at Meziantou.FuzzTesting.Solver.BitVector.Inverse(UInt64 value)" + Tail);
        var regex = CrashAnalyzer.FromException(CrashKind.Exception, "System.Exception", "a", "System.Exception: a\n   at Meziantou.FuzzTesting.Runtime.RegexGenerator.Parser.Parse()" + Tail);
        Assert.Equal(["Meziantou.FuzzTesting.Solver.BitVector.Inverse", "SelfFuzz.Targets.Run"], solver.Frames);
        Assert.Equal(["Meziantou.FuzzTesting.Runtime.RegexGenerator.Parser.Parse", "SelfFuzz.Targets.Run"], regex.Frames);
        Assert.NotEqual(solver.Hash, regex.Hash);
    }

    [Theory]
    [InlineData("Meziantou.FuzzTesting.Runtime.CmpLog.Int32Parse(String s)")]
    [InlineData("Meziantou.FuzzTesting.Runtime.CmpLogJson.Parse(String s)")]
    [InlineData("Meziantou.FuzzTesting.Runtime.Symbolic.Call()")]
    [InlineData("Meziantou.FuzzTesting.FuzzInput.ReadString()")]
    [InlineData("Meziantou.FuzzTesting.Core.FuzzTargetInvoker+VoidCall`1.Invoke(Meziantou.FuzzTesting.FuzzInput)")]
    [InlineData("Meziantou.FuzzTesting.Engine.InProcessExecutor.Run(ReadOnlySpan`1 data)")]
    [InlineData("Meziantou.FuzzTesting.Xunit.FuzzRegressionCase.Run()")]
    public void ExceptionFrames_SkipTheHooksAndTheHosts(string frame)
    {
        Assert.Equal(["Lib.A"], CrashAnalyzer.GetExceptionFrames("System.Exception: boom\n   at " + frame + "\n   at Lib.A()"));
    }

    [Fact]
    public void StackOverflow_RepeatedFormat()
    {
        var output = """
            Stack overflow.
            Repeated 32179 times:
            --------------------------------
               at Lib.Parser.ParseExpression(Int32)
               at Lib.Parser.ParseTerm(Int32)
            --------------------------------
               at Lib.Parser.Parse(System.String)
               at DynamicClass.FuzzTarget_Parse(System.Object[], Meziantou.FuzzTesting.FuzzInput)
            """;
        var crash = CrashAnalyzer.FromProcessExit(-1073741571, output);
        Assert.Equal(CrashKind.StackOverflow, crash.Kind);
        Assert.Equal(["Lib.Parser.ParseExpression (recursive)", "Lib.Parser.ParseTerm (recursive)", "Lib.Parser.Parse"], crash.Frames);
        Assert.Equal("Stack overflow in Lib.Parser.ParseExpression", crash.Message);
    }

    [Fact]
    public void StackOverflow_OldFormat_FoldsRecursion()
    {
        var output = """
            Stack overflow.
               at Lib.Parser.ParseTerm(Int32)
               at Lib.Parser.ParseExpression(Int32)
               at Lib.Parser.ParseTerm(Int32)
               at Lib.Parser.ParseExpression(Int32)
               at Lib.Parser.Parse(System.String)
            """;
        var crash = CrashAnalyzer.FromProcessExit(134, output);
        Assert.Equal(CrashKind.StackOverflow, crash.Kind);
        Assert.Equal(["Lib.Parser.ParseTerm (recursive)", "Lib.Parser.ParseExpression (recursive)", "Lib.Parser.Parse"], crash.Frames);
    }

    [Fact]
    public void StackOverflow_HashDoesNotDependOnWhereTheCycleOverflowed()
    {
        var first = CrashAnalyzer.FromProcessExit(134, "Stack overflow.\n   at A()\n   at B()\n   at A()\n   at B()\n   at Main()");
        var second = CrashAnalyzer.FromProcessExit(134, "Stack overflow.\n   at B()\n   at A()\n   at B()\n   at A()\n   at Main()");
        var repeated = CrashAnalyzer.FromProcessExit(134, "Stack overflow.\nRepeated 10 times:\n---\n   at B()\n   at A()\n---\n   at Main()");
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(first.Hash, repeated.Hash);
    }

    [Fact]
    public void StackOverflow_FromExitCodeOnly()
    {
        Assert.Equal(CrashKind.StackOverflow, CrashAnalyzer.FromProcessExit(unchecked((int)0xC00000FD), "").Kind);
    }

    [Theory]
    [InlineData(0, "Process terminated. Something bad", CrashKind.FailFast)]
    [InlineData(unchecked((int)0x80131623), "", CrashKind.FailFast)]
    [InlineData(unchecked((int)0xC0000005), "", CrashKind.AccessViolation)]
    [InlineData(139, "", CrashKind.AccessViolation)]
    [InlineData(134, "Fatal error. System.AccessViolationException: Attempted to read or write protected memory.", CrashKind.AccessViolation)]
    [InlineData(134, "Unhandled exception. System.OutOfMemoryException: Insufficient memory", CrashKind.OutOfMemory)]
    [InlineData(42, "", CrashKind.UnexpectedExit)]
    public void ProcessExit_Classification(int exitCode, string output, CrashKind expected)
    {
        var crash = CrashAnalyzer.FromProcessExit(exitCode, output);
        Assert.Equal(expected, crash.Kind);
        Assert.Equal(exitCode, crash.ExitCode);
    }

    [Fact]
    public void ProcessExit_DifferentExitCodes_DifferentHashes()
    {
        Assert.NotEqual(CrashAnalyzer.FromProcessExit(1, "").Hash, CrashAnalyzer.FromProcessExit(2, "").Hash);
    }

    [Theory]
    [InlineData(CrashKind.Exception, "exception")]
    [InlineData(CrashKind.StackOverflow, "stackoverflow")]
    [InlineData(CrashKind.OutOfMemory, "oom")]
    [InlineData(CrashKind.LargeAllocation, "large-alloc")]
    [InlineData(CrashKind.Timeout, "timeout")]
    public void CrashKind_FileName(CrashKind kind, string expected)
    {
        Assert.Equal(expected, kind.ToFileName());
    }
}
