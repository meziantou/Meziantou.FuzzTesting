using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Agent;

/// <summary>Runs a target instrumented for concolic execution, with the expressions of its parameters.</summary>
internal static class SymbolicExecution
{
    public static void Run(FuzzTargetInvoker invoker, FuzzInput input)
    {
        if (!invoker.TryDecodeArguments(input, out var arguments, out var reads))
        {
            // Spans can't be passed through an array: run with concrete parameters, FuzzInput reads are still tracked
            Symbolic.BeginExecution(() => input.Reads.Length);
            try
            {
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
            var parameters = invoker.Target.Method.GetParameters();
            var nodes = new int[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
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
                else if (TryGetStackWidth(type, out var stackWidth) && TryGetIntegerType(read.Kind, out var width, out var signed))
                {
                    nodes[i] = Symbolic.CreateInputValue(start, width, signed, stackWidth);
                }
            }

            Symbolic.SetArguments(nodes, Symbolic.GetMethodKey(invoker.Target.Method.Name, parameters.Length));
            invoker.InvokeAndWait(arguments);
        }
        finally
        {
            Symbolic.EndExecution();
        }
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
