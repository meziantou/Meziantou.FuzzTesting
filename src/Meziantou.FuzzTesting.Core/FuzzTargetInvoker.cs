using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Meziantou.FuzzTesting.Core;

/// <summary>Calls a fuzz target with parameters decoded from a <see cref="FuzzInput"/>.</summary>
/// <remarks>
/// <para>
/// The parameters are decoded from the input in declaration order. The last <c>string</c>, <c>byte[]</c> or collection
/// parameter takes the rest of the input. A <see cref="FuzzInput"/> parameter, if any, must be the last one and gets the
/// bytes the other parameters didn't use.
/// </para>
/// <para>
/// The call is bound once: a generic class, instantiated with the types of the parameters, decodes each one with a typed
/// delegate and calls the target through its function pointer, so invoking the target doesn't use reflection. It
/// doesn't generate code either: it works when the runtime doesn't support dynamic code, as in a fuzz project with
/// <c>PublishAot</c>, whose runtimeconfig.json disables it. A target with more parameters than the generic classes is
/// called with reflection (spans can't be boxed: such a target can't have one).
/// </para>
/// </remarks>
public sealed partial class FuzzTargetInvoker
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

        var returnType = method.ReturnType;
        if (returnType.IsByRef || returnType.IsByRefLike || returnType.IsPointer)
            throw new FuzzTargetException($"Return type '{returnType}' is not supported.");

        var resultConversion = GetResultConversion(returnType);
        var function = method.MethodHandle.GetFunctionPointer();
        TargetCall call;
        if (parameters.Length <= MaxGenericParameterCount)
        {
            // The target is called through its function pointer, not with "call": the JIT can't inline it into the
            // generic call, so the target is always a frame of the stack traces (crash reports and deduplication), even
            // when it is small and built in Release
            var argumentDecoders = new Delegate[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                argumentDecoders[i] = GetArgumentDecoder(parameters[i].ParameterType, decoders[i]);
            }

            var typeArguments = parameters.Select(p => p.ParameterType).ToList();
            object?[] constructorArguments;
            Type callDefinition;
            if (returnType == typeof(void))
            {
                callDefinition = VoidCallDefinitions[parameters.Length];
                constructorArguments = parameters.Length == 0 ? [function] : [argumentDecoders, function];
            }
            else
            {
                callDefinition = ResultCallDefinitions[parameters.Length];
                typeArguments.Add(returnType);
                constructorArguments = parameters.Length == 0 ? [function, resultConversion] : [argumentDecoders, function, resultConversion];
            }

            var callType = typeArguments.Count == 0 ? callDefinition : callDefinition.MakeGenericType([.. typeArguments]);
            call = (TargetCall)Activator.CreateInstance(callType, constructorArguments)!;
        }
        else
        {
            var spanParameter = parameters.FirstOrDefault(p => p.ParameterType.IsByRefLike);
            if (spanParameter is not null)
                throw new FuzzTargetException($"Fuzz target '{target.FullName}' has {parameters.Length} parameters and a '{spanParameter.ParameterType}' parameter: a target with more than {MaxGenericParameterCount} parameters can't have a span parameter. Read some of the values from a FuzzInput parameter instead.");

            var boxingDecoders = new Func<FuzzInput, object?>[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                boxingDecoders[i] = decoders[i] is Delegate decoder
                    ? (Func<FuzzInput, object?>)BoxingDecoderMethod.MakeGenericMethod(parameters[i].ParameterType).Invoke(obj: null, [decoder])!
                    : IdentityDecoder;
            }

            call = new ReflectionCall(method, boxingDecoders, resultConversion);
        }

        return new FuzzTargetInvoker(target, call.Invoke, decoders);
    }

    private static readonly Func<FuzzInput, FuzzInput> IdentityDecoder = static input => input;

    private static readonly MethodInfo BoxingDecoderMethod = typeof(FuzzTargetInvoker).GetMethod(nameof(CreateBoxingDecoder), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo ValueTaskToTaskMethod = typeof(FuzzTargetInvoker).GetMethod(nameof(ValueTaskToTask), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Returns the decoder of a parameter as a <c>Func&lt;FuzzInput, T&gt;</c>, the type the generic calls take.</summary>
    private static Delegate GetArgumentDecoder(Type parameterType, object? decoder)
    {
        if (decoder is null)
            return IdentityDecoder; // The FuzzInput parameter

        var delegateType = typeof(Func<,>).MakeGenericType(typeof(FuzzInput), parameterType);
        var typedDecoder = (Delegate)decoder;
        if (typedDecoder.GetType() == delegateType)
            return typedDecoder;

        // A span decoder (ReadOnlySpanDecoder, SpanDecoder): the same method, bound as a Func
        return Delegate.CreateDelegate(delegateType, typedDecoder.Target, typedDecoder.Method);
    }

    /// <summary>The conversion of the value returned by the target: a <see cref="ValueTask"/> becomes a <see cref="Task"/>. <see langword="null"/> when the boxed value is returned as is.</summary>
    private static Func<object?, object?>? GetResultConversion(Type returnType)
    {
        if (returnType == typeof(ValueTask))
            return static result => ((ValueTask)result!).AsTask();

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            return ValueTaskToTaskMethod.MakeGenericMethod(returnType.GetGenericArguments()[0]).CreateDelegate<Func<object?, object?>>();

        return null;
    }

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "Bound to a Func<object?, object?> with reflection")]
    private static object ValueTaskToTask<T>(object? result) => ((ValueTask<T>)result!).AsTask();

    private static Func<FuzzInput, object?> CreateBoxingDecoder<T>(Func<FuzzInput, T> decoder) => input => decoder(input);

    /// <summary>Decodes the arguments and calls the target.</summary>
    private abstract class TargetCall
    {
        public abstract object? Invoke(FuzzInput input);
    }

    /// <summary>The call of a target with more parameters than the generic calls: the arguments are boxed and the target is called with reflection.</summary>
    private sealed class ReflectionCall(MethodInfo method, Func<FuzzInput, object?>[] decoders, Func<object?, object?>? convert) : TargetCall
    {
        public override object? Invoke(FuzzInput input)
        {
            var arguments = new object?[decoders.Length];
            for (var i = 0; i < decoders.Length; i++)
            {
                arguments[i] = decoders[i](input);
            }

            var result = method.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
            return convert is null ? result : convert(result);
        }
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
}
