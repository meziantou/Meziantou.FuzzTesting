// The generic calls of FuzzTargetInvoker for the delegates of the targets defined at run time, one class per number of
// parameters, without and with a return value. Generated, like FuzzTargetInvoker.Calls.cs: one pattern for every arity.
//
// AggressiveOptimization: the method is not profiled (no tiered PGO), so the JIT can't guess the target of the delegate and
// inline it. The lambda is then always a frame of the stack traces, which identify the crashes.
using System.Runtime.CompilerServices;

namespace Meziantou.FuzzTesting.Core;

public sealed partial class FuzzTargetInvoker
{
    /// <summary>The generic definitions of the calls of delegates returning <see langword="void"/>, by number of parameters.</summary>
    private static readonly Type[] VoidDelegateCallDefinitions =
    [
        typeof(VoidDelegateCall),
        typeof(VoidDelegateCall<>),
        typeof(VoidDelegateCall<,>),
        typeof(VoidDelegateCall<,,>),
        typeof(VoidDelegateCall<,,,>),
        typeof(VoidDelegateCall<,,,,>),
        typeof(VoidDelegateCall<,,,,,>),
        typeof(VoidDelegateCall<,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,,,,,>),
        typeof(VoidDelegateCall<,,,,,,,,,,,,,,,>),
    ];

    /// <summary>The generic definitions of the calls of delegates returning a value (the last type argument), by number of parameters.</summary>
    private static readonly Type[] ResultDelegateCallDefinitions =
    [
        typeof(ResultDelegateCall<>),
        typeof(ResultDelegateCall<,>),
        typeof(ResultDelegateCall<,,>),
        typeof(ResultDelegateCall<,,,>),
        typeof(ResultDelegateCall<,,,,>),
        typeof(ResultDelegateCall<,,,,,>),
        typeof(ResultDelegateCall<,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,,,,,>),
        typeof(ResultDelegateCall<,,,,,,,,,,,,,,,,>),
    ];

    /// <summary>The types of the delegates the calls take, by number of parameters.</summary>
    private static readonly Type[] ActionDefinitions =
    [
        typeof(Action),
        typeof(Action<>),
        typeof(Action<,>),
        typeof(Action<,,>),
        typeof(Action<,,,>),
        typeof(Action<,,,,>),
        typeof(Action<,,,,,>),
        typeof(Action<,,,,,,>),
        typeof(Action<,,,,,,,>),
        typeof(Action<,,,,,,,,>),
        typeof(Action<,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,,,,,>),
    ];

    private static readonly Type[] FuncDefinitions =
    [
        typeof(Func<>),
        typeof(Func<,>),
        typeof(Func<,,>),
        typeof(Func<,,,>),
        typeof(Func<,,,,>),
        typeof(Func<,,,,,>),
        typeof(Func<,,,,,,>),
        typeof(Func<,,,,,,,>),
        typeof(Func<,,,,,,,,>),
        typeof(Func<,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,,,,,>),
    ];

    private sealed class VoidDelegateCall(Action target) : TargetCall
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            target();
            return null;
        }
    }

    private sealed class ResultDelegateCall<TResult>(Func<TResult> target, Func<object?, object?>? convert) : TargetCall
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            object? result = target();
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1>(Delegate[] decoders, Action<T1> target) : TargetCall
        where T1 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            target(arg1);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, TResult>(Delegate[] decoders, Func<T1, TResult> target, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            object? result = target(arg1);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2>(Delegate[] decoders, Action<T1, T2> target) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            target(arg1, arg2);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, TResult>(Delegate[] decoders, Func<T1, T2, TResult> target, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            object? result = target(arg1, arg2);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3>(Delegate[] decoders, Action<T1, T2, T3> target) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            target(arg1, arg2, arg3);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, TResult>(Delegate[] decoders, Func<T1, T2, T3, TResult> target, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            object? result = target(arg1, arg2, arg3);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4>(Delegate[] decoders, Action<T1, T2, T3, T4> target) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            target(arg1, arg2, arg3, arg4);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, TResult> target, Func<object?, object?>? convert) : TargetCall
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
    {
        private readonly Func<FuzzInput, T1> _decoder1 = (Func<FuzzInput, T1>)decoders[0];
        private readonly Func<FuzzInput, T2> _decoder2 = (Func<FuzzInput, T2>)decoders[1];
        private readonly Func<FuzzInput, T3> _decoder3 = (Func<FuzzInput, T3>)decoders[2];
        private readonly Func<FuzzInput, T4> _decoder4 = (Func<FuzzInput, T4>)decoders[3];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            object? result = target(arg1, arg2, arg3, arg4);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5>(Delegate[] decoders, Action<T1, T2, T3, T4, T5> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            target(arg1, arg2, arg3, arg4, arg5);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            object? result = target(arg1, arg2, arg3, arg4, arg5);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            target(arg1, arg2, arg3, arg4, arg5, arg6);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override object? Invoke(FuzzInput input)
        {
            var arg1 = _decoder1(input);
            var arg2 = _decoder2(input);
            var arg3 = _decoder3(input);
            var arg4 = _decoder4(input);
            var arg5 = _decoder5(input);
            var arg6 = _decoder6(input);
            var arg7 = _decoder7(input);
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);
            return convert is null ? result : convert(result);
        }
    }

    private sealed class VoidDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(Delegate[] decoders, Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16> target) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);
            return null;
        }
    }

    private sealed class ResultDelegateCall<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, TResult>(Delegate[] decoders, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16, TResult> target, Func<object?, object?>? convert) : TargetCall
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            object? result = target(arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);
            return convert is null ? result : convert(result);
        }
    }
}
