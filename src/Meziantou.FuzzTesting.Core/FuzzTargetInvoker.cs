using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;

namespace Meziantou.FuzzTesting.Core;

/// <summary>Calls a fuzz target with parameters decoded from a <see cref="FuzzInput"/>.</summary>
/// <remarks>
/// The parameters are decoded from the input in declaration order. The last <c>string</c>, <c>byte[]</c> or collection
/// parameter takes the rest of the input. A <see cref="FuzzInput"/> parameter, if any, must be the last one and gets the
/// bytes the other parameters didn't use. The call is compiled once, so invoking the target doesn't use reflection.
/// </remarks>
public sealed class FuzzTargetInvoker
{
    private readonly Func<FuzzInput, object?> _invoke;
    private readonly object?[] _decoders;

    private FuzzTargetInvoker(FuzzTargetDescriptor target, Func<FuzzInput, object?> invoke, object?[] decoders)
    {
        Target = target;
        _invoke = invoke;
        _decoders = decoders;
    }

    public FuzzTargetDescriptor Target { get; }

    /// <summary>Validates the method signature and compiles the call.</summary>
    /// <exception cref="FuzzTargetException">The method signature is not supported.</exception>
    public static FuzzTargetInvoker Create(FuzzTargetDescriptor target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Definition is { } definition)
        {
            // Like a method with a ReadOnlySpan<byte> parameter: the whole input, read as the remaining bytes
            var callback = definition.Callback;
            ReadOnlySpanDecoder decoder = static input => input.ReadRemainingBytesAsSpan();
            return new FuzzTargetInvoker(target, input =>
            {
                callback(input.ReadRemainingBytesAsSpan());
                return null;
            }, [decoder]);
        }

        var method = target.Method;
        if (!method.IsStatic)
            throw new FuzzTargetException($"Fuzz target '{target.FullName}' must be static.");

        if (method.ContainsGenericParameters)
            throw new FuzzTargetException($"Fuzz target '{target.FullName}' must not be generic.");

        var parameters = method.GetParameters();
        var fuzzInputCount = parameters.Count(p => p.ParameterType == typeof(FuzzInput));
        if (fuzzInputCount > 1)
            throw new FuzzTargetException($"Fuzz target '{target.FullName}' has {fuzzInputCount} FuzzInput parameters. Only one is allowed: use typed parameters or several reads on the same FuzzInput.");

        if (fuzzInputCount == 1 && parameters[^1].ParameterType != typeof(FuzzInput))
            throw new FuzzTargetException($"The FuzzInput parameter of fuzz target '{target.FullName}' must be the last parameter.");

        var factory = new FuzzValueDecoders(method.Module.Assembly);
        var decoders = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter.ParameterType.IsByRef)
                throw new FuzzTargetException($"Parameter '{parameter.Name}' of fuzz target '{target.FullName}' must not be ref, out or in.");

            if (parameter.ParameterType == typeof(FuzzInput))
                continue;

            decoders[i] = factory.CreateParameterDecoder(parameter, isLast: i == parameters.Length - 1);
        }

        var dynamicMethod = new DynamicMethod("FuzzTarget_" + method.Name, typeof(object), [typeof(object[]), typeof(FuzzInput)], method.Module, skipVisibility: true);
        var il = dynamicMethod.GetILGenerator();
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType == typeof(FuzzInput))
            {
                il.Emit(OpCodes.Ldarg_1);
                continue;
            }

            var decoderType = decoders[i]!.GetType();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Castclass, decoderType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, decoderType.GetMethod("Invoke")!);
        }

        // The target is called through its function pointer (the last item of the state), not with "call": the JIT
        // can't inline it into this method, so the target is always a frame of the stack traces (crash reports and
        // deduplication), even when it is small and built in Release.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, parameters.Length);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Unbox_Any, typeof(IntPtr));
        il.EmitCalli(OpCodes.Calli, CallingConventions.Standard, method.ReturnType, [.. parameters.Select(p => p.ParameterType)], optionalParameterTypes: null);
        EmitReturn(il, method.ReturnType);

        object?[] state = [.. decoders, method.MethodHandle.GetFunctionPointer()];
        var invoke = (Func<FuzzInput, object?>)dynamicMethod.CreateDelegate(typeof(Func<FuzzInput, object?>), state);
        return new FuzzTargetInvoker(target, invoke, decoders);
    }

    /// <summary>Calls the target. Returns the value returned by the target (a <see cref="Task"/> for async targets, including <see cref="ValueTask"/> ones).</summary>
    public object? Invoke(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return _invoke(input);
    }

    /// <summary>Calls the target and waits for it to complete if it is asynchronous. Exceptions are not wrapped.</summary>
    public void InvokeAndWait(FuzzInput input)
    {
        if (Invoke(input) is Task task)
        {
            task.GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Decodes the parameters from the input, like <see cref="Invoke"/> does, without calling the target. For each
    /// parameter, <paramref name="reads"/> gets the range of the reads (in <see cref="FuzzInput.Reads"/>) done to decode it.
    /// Returns <see langword="false"/> when a parameter can't be stored in an array (spans).
    /// </summary>
    public bool TryDecodeArguments(FuzzInput input, [NotNullWhen(true)] out object?[]? arguments, [NotNullWhen(true)] out Range[]? reads)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parameters = Target.Method.GetParameters();
        if (parameters.Any(p => p.ParameterType.IsByRefLike))
        {
            arguments = null;
            reads = null;
            return false;
        }

        arguments = new object?[parameters.Length];
        reads = new Range[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var start = input.Reads.Length;
            if (_decoders[i] is Delegate decoder)
            {
                try
                {
                    arguments[i] = decoder.DynamicInvoke(input);
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Throw(ex.InnerException);
                }
            }
            else
            {
                arguments[i] = input;
            }

            reads[i] = new Range(start, input.Reads.Length);
        }

        return true;
    }

    /// <summary>Calls the target with arguments from <see cref="TryDecodeArguments"/> and waits for it to complete if it is asynchronous. Exceptions are not wrapped.</summary>
    public void InvokeAndWait(object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var result = Target.Method.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
        switch (result)
        {
            case Task task:
                task.GetAwaiter().GetResult();
                break;
            case ValueTask valueTask:
                valueTask.GetAwaiter().GetResult();
                break;
            case not null when result.GetType().IsGenericType && result.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>):
                var asTask = (Task)result.GetType().GetMethod(nameof(ValueTask.AsTask), Type.EmptyTypes)!.Invoke(result, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null)!;
                asTask.GetAwaiter().GetResult();
                break;
        }
    }

    private static void EmitReturn(ILGenerator il, Type returnType)
    {
        if (returnType.IsByRef || returnType.IsByRefLike || returnType.IsPointer)
        {
            throw new FuzzTargetException($"Return type '{returnType}' is not supported.");
        }

        if (returnType == typeof(void))
        {
            il.Emit(OpCodes.Ldnull);
        }
        else if (returnType == typeof(ValueTask) || (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>)))
        {
            var local = il.DeclareLocal(returnType);
            il.Emit(OpCodes.Stloc, local);
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Call, returnType.GetMethod(nameof(ValueTask.AsTask), Type.EmptyTypes)!);
        }
        else if (returnType.IsValueType)
        {
            il.Emit(OpCodes.Box, returnType);
        }

        il.Emit(OpCodes.Ret);
    }
}
