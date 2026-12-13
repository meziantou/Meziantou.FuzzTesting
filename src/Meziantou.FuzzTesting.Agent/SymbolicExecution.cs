using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Agent;

/// <summary>Runs a target instrumented for concolic execution, with the expressions of its parameters.</summary>
internal static class SymbolicExecution
{
    /// <param name="invoker">The target.</param>
    /// <param name="input">The input, which tracks its reads.</param>
    /// <param name="data">The bytes of <paramref name="input"/>: the spans the target reads from them are symbolic.</param>
    public static void Run(FuzzTargetInvoker invoker, FuzzInput input, ReadOnlyMemory<byte> data)
    {
        if (!invoker.TryDecodeArguments(input, out var arguments, out var reads))
        {
            // Spans can't be passed through an array: run with concrete parameters, FuzzInput reads are still tracked,
            // and the spans of the input are symbolic
            Symbolic.BeginExecution(() => input.Reads.Length);
            try
            {
                RegisterInputMemory(input, data);
                invoker.InvokeAndWait(input);
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return;
        }

        Symbolic.BeginExecution(() => input.Reads.Length);
        try
        {
            RegisterInputMemory(input, data);
            var parameters = invoker.Target.Parameters;
            var nodes = new int[parameters.Count];
            for (var i = 0; i < parameters.Count; i++)
            {
                var (start, length) = reads[i].GetOffsetAndLength(input.Reads.Length);
                if (length != 1)
                    continue;

                var read = input.Reads[start];
                var type = parameters[i].ParameterType;
                if (arguments[i] is byte[] bytes && read.Kind is FuzzInputReadKind.Bytes or FuzzInputReadKind.RemainingBytes)
                {
                    Symbolic.RegisterInputBytes(bytes, start);
                }
                else if (arguments[i] is string text && read.Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString)
                {
                    Symbolic.RegisterInputString(text, start);
                }
                else if (TryGetStackWidth(type, out var stackWidth) && TryGetIntegerType(read.Kind, out var width, out var signed))
                {
                    nodes[i] = Symbolic.CreateInputValue(start, width, signed, stackWidth);
                }
            }

            // The arguments of an instance method (the lambda of a FuzzTargetDefinition) include the instance
            var method = invoker.Target.Method;
            Symbolic.SetArguments(nodes, Symbolic.GetMethodKey(method.Name, method.GetParameters().Length + (method.IsStatic ? 0 : 1)));
            invoker.InvokeAndWait(arguments);
        }
        finally
        {
            Symbolic.EndExecution();
        }
    }

    // The bytes of the input, whose spans (ReadOnlySpan<byte> parameter, FuzzInput.ReadBytesAsSpan) point into the buffer of
    // the agent: a byte belongs to the read of bytes that covers it, found when the target loads it
    private static void RegisterInputMemory(FuzzInput input, ReadOnlyMemory<byte> data)
    {
        if (!MemoryMarshal.TryGetArray(data, out var segment) || segment.Array is null)
            return;

        Symbolic.RegisterInputMemory(segment.Array, segment.Offset, segment.Count, offset =>
        {
            var reads = input.Reads;
            for (var i = reads.Length - 1; i >= 0; i--)
            {
                var read = reads[i];
                if (read.Kind is FuzzInputReadKind.Bytes or FuzzInputReadKind.RemainingBytes && offset >= read.Offset && offset < read.Offset + read.Length)
                    return ((long)i << 32) | (uint)(offset - read.Offset);
            }

            return -1;
        });
    }

    /// <summary>The width of a value of this type on the evaluation stack, for integer types.</summary>
    private static bool TryGetStackWidth(Type type, out int width)
    {
        if (type.IsEnum)
        {
            width = 0;
            return false;
        }

        width = Type.GetTypeCode(type) switch
        {
            TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Char or TypeCode.Int32 or TypeCode.UInt32 => 32,
            TypeCode.Int64 or TypeCode.UInt64 => 64,
            _ => 0,
        };

        return width > 0;
    }

    /// <summary>Same as the engine's input fields: the reads whose value can be written back into the input.</summary>
    private static bool TryGetIntegerType(FuzzInputReadKind kind, out int width, out bool signed)
    {
        (width, signed) = kind switch
        {
            FuzzInputReadKind.SByte => (8, true),
            FuzzInputReadKind.Byte => (8, false),
            FuzzInputReadKind.Int16 => (16, true),
            FuzzInputReadKind.UInt16 or FuzzInputReadKind.Char => (16, false),
            FuzzInputReadKind.Int32 => (32, true),
            FuzzInputReadKind.UInt32 => (32, false),
            FuzzInputReadKind.Int64 => (64, true),
            FuzzInputReadKind.UInt64 => (64, false),
            FuzzInputReadKind.IntegerInRange => (64, true),
            _ => (0, false),
        };

        return width > 0;
    }
}
