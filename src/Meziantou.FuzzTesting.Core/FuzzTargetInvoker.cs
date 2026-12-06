using System.Reflection;
using System.Reflection.Emit;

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

    private FuzzTargetInvoker(FuzzTargetDescriptor target, Func<FuzzInput, object?> invoke)
    {
        Target = target;
        _invoke = invoke;
    }

    public FuzzTargetDescriptor Target { get; }

    /// <summary>Validates the method signature and compiles the call.</summary>
    /// <exception cref="FuzzTargetException">The method signature is not supported.</exception>
    public static FuzzTargetInvoker Create(FuzzTargetDescriptor target)
    {
        ArgumentNullException.ThrowIfNull(target);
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
        var decoders = new object[parameters.Length];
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

            var decoderType = decoders[i].GetType();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Castclass, decoderType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, decoderType.GetMethod("Invoke")!);
        }

        il.Emit(OpCodes.Call, method);
        EmitReturn(il, method.ReturnType);

        var invoke = (Func<FuzzInput, object?>)dynamicMethod.CreateDelegate(typeof(Func<FuzzInput, object?>), decoders);
        return new FuzzTargetInvoker(target, invoke);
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
