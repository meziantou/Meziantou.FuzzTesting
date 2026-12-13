// The generic calls of FuzzTargetInvoker, one class per number of parameters, without and with a return value.
// Generated: one pattern for every arity. The constructor takes the decoders (when there are parameters), the function
// pointer of the target, and for a value the conversion of the result (null: returned boxed).
namespace Meziantou.FuzzTesting.Core;

public sealed partial class FuzzTargetInvoker
{
    /// <summary>The largest number of parameters of the generic calls.</summary>
    internal const int MaxGenericParameterCount = 16;

    /// <summary>The generic definitions of the calls of targets returning <see langword="void"/>, by number of parameters.</summary>
    private static readonly Type[] VoidCallDefinitions =
    [
        typeof(VoidCall),
        typeof(VoidCall<>),
        typeof(VoidCall<,>),
        typeof(VoidCall<,,>),
        typeof(VoidCall<,,,>),
        typeof(VoidCall<,,,,>),
        typeof(VoidCall<,,,,,>),
        typeof(VoidCall<,,,,,,>),
        typeof(VoidCall<,,,,,,,>),
        typeof(VoidCall<,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,,,,,>),
        typeof(VoidCall<,,,,,,,,,,,,,,,>),
    ];

    /// <summary>The generic definitions of the calls of targets returning a value (the last type argument), by number of parameters.</summary>
    private static readonly Type[] ResultCallDefinitions =
    [
        typeof(ResultCall<>),
        typeof(ResultCall<,>),
        typeof(ResultCall<,,>),
        typeof(ResultCall<,,,>),
        typeof(ResultCall<,,,,>),
        typeof(ResultCall<,,,,,>),
        typeof(ResultCall<,,,,,,>),
        typeof(ResultCall<,,,,,,,>),
        typeof(ResultCall<,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,,,,,>),
        typeof(ResultCall<,,,,,,,,,,,,,,,,>),
    ];

    private sealed unsafe class VoidCall(nint function) : TargetCall
    {
        private readonly delegate*<void> _function = (delegate*<void>)function;

        public override object? Invoke(FuzzInput input)
        {
            _function();
            return null;
        }
    }

    private sealed unsafe class ResultCall<TResult>(nint function, Func<object?, object?>? convert) : TargetCall
    {
        private readonly delegate*<TResult> _function = (delegate*<TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            object? result = _function();
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly delegate*<T1, void> _function = (delegate*<T1, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            _function(arg1);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly delegate*<T1, TResult> _function = (delegate*<T1, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            object? result = _function(arg1);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly delegate*<T1, T2, void> _function = (delegate*<T1, T2, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            _function(arg1, arg2);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly delegate*<T1, T2, TResult> _function = (delegate*<T1, T2, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            object? result = _function(arg1, arg2);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly delegate*<T1, T2, T3, void> _function = (delegate*<T1, T2, T3, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            _function(arg1, arg2, arg3);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly delegate*<T1, T2, T3, TResult> _function = (delegate*<T1, T2, T3, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            object? result = _function(arg1, arg2, arg3);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly delegate*<T1, T2, T3, T4, void> _function = (delegate*<T1, T2, T3, T4, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            _function(arg1, arg2, arg3, arg4);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly delegate*<T1, T2, T3, T4, TResult> _function = (delegate*<T1, T2, T3, T4, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            object? result = _function(arg1, arg2, arg3, arg4);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly delegate*<T1, T2, T3, T4, T5, void> _function = (delegate*<T1, T2, T3, T4, T5, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            _function(arg1, arg2, arg3, arg4, arg5);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly delegate*<T1, T2, T3, T4, T5, TResult> _function = (delegate*<T1, T2, T3, T4, T5, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
        where T15 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly Func<FuzzInput, T15> _decoder15 = (Func<FuzzInput, T15>)decoders[14];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            var arg15 = _decoder15(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
        where T15 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly Func<FuzzInput, T15> _decoder15 = (Func<FuzzInput, T15>)decoders[14];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            var arg15 = _decoder15(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);
            return _convert is null ? result : _convert(result);
        }
    }

    private sealed unsafe class VoidCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(Delegate[] decoders, nint function) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
        where T15 : allows ref struct
        where T16 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly Func<FuzzInput, T15> _decoder15 = (Func<FuzzInput, T15>)decoders[14];
        private readonly Func<FuzzInput, T16> _decoder16 = (Func<FuzzInput, T16>)decoders[15];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, void> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, void>)function;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            var arg15 = _decoder15(input);
            var arg16 = _decoder16(input);
            _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);
            return null;
        }
    }

    private sealed unsafe class ResultCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, TResult>(Delegate[] decoders, nint function, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
        where T5 : allows ref struct
        where T6 : allows ref struct
        where T7 : allows ref struct
        where T8 : allows ref struct
        where T9 : allows ref struct
        where T10 : allows ref struct
        where T11 : allows ref struct
        where T12 : allows ref struct
        where T13 : allows ref struct
        where T14 : allows ref struct
        where T15 : allows ref struct
        where T16 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];
        private readonly Func<FuzzInput, T5> _decoder5 = (Func<FuzzInput, T5>)decoders[4];
        private readonly Func<FuzzInput, T6> _decoder6 = (Func<FuzzInput, T6>)decoders[5];
        private readonly Func<FuzzInput, T7> _decoder7 = (Func<FuzzInput, T7>)decoders[6];
        private readonly Func<FuzzInput, T8> _decoder8 = (Func<FuzzInput, T8>)decoders[7];
        private readonly Func<FuzzInput, T9> _decoder9 = (Func<FuzzInput, T9>)decoders[8];
        private readonly Func<FuzzInput, T10> _decoder10 = (Func<FuzzInput, T10>)decoders[9];
        private readonly Func<FuzzInput, T11> _decoder11 = (Func<FuzzInput, T11>)decoders[10];
        private readonly Func<FuzzInput, T12> _decoder12 = (Func<FuzzInput, T12>)decoders[11];
        private readonly Func<FuzzInput, T13> _decoder13 = (Func<FuzzInput, T13>)decoders[12];
        private readonly Func<FuzzInput, T14> _decoder14 = (Func<FuzzInput, T14>)decoders[13];
        private readonly Func<FuzzInput, T15> _decoder15 = (Func<FuzzInput, T15>)decoders[14];
        private readonly Func<FuzzInput, T16> _decoder16 = (Func<FuzzInput, T16>)decoders[15];
        private readonly delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, TResult> _function = (delegate*<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, TResult>)function;
        private readonly Func<object?, object?>? _convert = convert;

        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            var arg8 = _decoder8(input);
            var arg9 = _decoder9(input);
            var arg10 = _decoder10(input);
            var arg11 = _decoder11(input);
            var arg12 = _decoder12(input);
            var arg13 = _decoder13(input);
            var arg14 = _decoder14(input);
            var arg15 = _decoder15(input);
            var arg16 = _decoder16(input);
            object? result = _function(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);
            return _convert is null ? result : _convert(result);
        }
    }
}
