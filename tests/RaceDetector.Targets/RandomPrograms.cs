using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;

namespace RaceDetector.Targets;

/// <summary>
/// Programs made of random valid IL. Each one is a method with a single thread, so it must give the same result with and
/// without the detector. They are saved in an assembly, because the detector only rewrites those that come from a file.
/// </summary>
internal static class RandomPrograms
{
    /// <summary>What a program can execute, so that it always ends.</summary>
    private const int Fuel = 2000;

    public static int Generate(string path, int seed, int count)
    {
        new Generator(seed).Save(path, count);
        return 0;
    }

    public static int Run(string path)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
        var programs = assembly.GetType("Programs", throwOnError: true)!;
        var state = assembly.GetType("State", throwOnError: true)!;
        for (var i = 0; programs.GetMethod("M" + i.ToString(CultureInfo.InvariantCulture)) is { } method; i++)
        {
            state.GetMethod("Reset")!.Invoke(null, [Fuel]);
            string result;
            try
            {
                result = string.Create(CultureInfo.InvariantCulture, $"{method.CreateDelegate<Func<int, int>>()(i % 7)}");
            }
            catch (Exception exception) when (exception is not InvalidProgramException)
            {
                result = exception.GetType().Name;
            }

            var fields = state.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.FieldType.IsPrimitive);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{i}: {result} {string.Join(' ', fields.Select(field => field.GetValue(null)))}"));
        }

        return 0;
    }

    private sealed class Generator(int seed)
    {
#pragma warning disable CA5394 // The same seed must give the same programs
        private readonly Random _random = new(seed);
        private readonly List<MethodBuilder> _methods = [];
        private readonly List<LocalBuilder> _numbers = [];
        private FieldInfo _fuel = null!;
        private FieldInfo _number = null!;
        private FieldInfo _long = null!;
        private FieldInfo _volatile = null!;
        private FieldInfo _array = null!;
        private FieldInfo _pairs = null!;
        private FieldInfo _node = null!;
        private FieldInfo _box = null!;
        private FieldInfo _left = null!;
        private FieldInfo _right = null!;
        private FieldInfo _value = null!;
        private FieldInfo _pair = null!;
        private FieldInfo _next = null!;
        private FieldInfo _boxValue = null!;
        private FieldInfo _boxShared = null!;
        private MethodInfo _identity = null!;
        private Type _pairType = null!;
        private LocalBuilder _long1 = null!;
        private LocalBuilder _pair1 = null!;
        private ILGenerator _il = null!;
        private int _loops;
        private bool _isInHandler;

        public void Save(string path, int count)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(Path.GetFileNameWithoutExtension(path)), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule("Programs");
            var types = DefineTypes(module);
            var programs = module.DefineType("Programs", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            _identity = DefineIdentity(programs);
            for (var i = 0; i < count; i++)
            {
                var method = programs.DefineMethod("M" + i.ToString(CultureInfo.InvariantCulture), MethodAttributes.Public | MethodAttributes.Static, typeof(int), [typeof(int)]);
                EmitMethod(method);
                _methods.Add(method);
            }

            foreach (var type in types)
            {
                type.CreateType();
            }

            programs.CreateType();
            assembly.Save(path);
        }

        private TypeBuilder[] DefineTypes(ModuleBuilder module)
        {
            var pair = module.DefineType("Pair", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, typeof(ValueType));
            _left = pair.DefineField("Left", typeof(int), FieldAttributes.Public);
            _right = pair.DefineField("Right", typeof(long), FieldAttributes.Public);
            _pairType = pair;

            var node = module.DefineType("Node", TypeAttributes.Public | TypeAttributes.Class);
            _value = node.DefineField("Value", typeof(int), FieldAttributes.Public);
            _pair = node.DefineField("Pair", pair, FieldAttributes.Public);
            _next = node.DefineField("Next", node, FieldAttributes.Public);
            var nodeConstructor = node.DefineDefaultConstructor(MethodAttributes.Public);

            var box = module.DefineType("Box", TypeAttributes.Public | TypeAttributes.Class);
            var parameter = box.DefineGenericParameters("T")[0];
            var boxValue = box.DefineField("Value", parameter, FieldAttributes.Public);
            var boxShared = box.DefineField("Shared", parameter, FieldAttributes.Public | FieldAttributes.Static);
            var boxConstructor = box.DefineDefaultConstructor(MethodAttributes.Public);
            var boxOfPair = box.MakeGenericType(pair);
            _boxValue = TypeBuilder.GetField(boxOfPair, boxValue);
            _boxShared = TypeBuilder.GetField(boxOfPair, boxShared);

            var state = module.DefineType("State", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            const FieldAttributes Static = FieldAttributes.Public | FieldAttributes.Static;
            _fuel = state.DefineField("Fuel", typeof(int), Static);
            _number = state.DefineField("Number", typeof(int), Static);
            _long = state.DefineField("Long", typeof(long), Static);
            _volatile = state.DefineField("Volatile", typeof(int), [typeof(System.Runtime.CompilerServices.IsVolatile)], null, Static);
            _array = state.DefineField("Array", typeof(int[]), Static);
            _pairs = state.DefineField("Pairs", pair.MakeArrayType(), Static);
            _node = state.DefineField("Node", node, Static);
            _box = state.DefineField("Box", boxOfPair, Static);

            var il = state.DefineMethod("Reset", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(int)]).GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Stsfld, _fuel);
            foreach (var field in new[] { _number, _volatile })
            {
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Stsfld, field);
            }

            il.Emit(OpCodes.Ldc_I8, 5L);
            il.Emit(OpCodes.Stsfld, _long);
            il.Emit(OpCodes.Ldc_I4_8);
            il.Emit(OpCodes.Newarr, typeof(int));
            il.Emit(OpCodes.Stsfld, _array);
            il.Emit(OpCodes.Ldc_I4_8);
            il.Emit(OpCodes.Newarr, pair);
            il.Emit(OpCodes.Stsfld, _pairs);
            il.Emit(OpCodes.Newobj, nodeConstructor);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Newobj, nodeConstructor);
            il.Emit(OpCodes.Stfld, _next); // The next one of the second node is null
            il.Emit(OpCodes.Stsfld, _node);
            il.Emit(OpCodes.Newobj, TypeBuilder.GetConstructor(boxOfPair, boxConstructor));
            il.Emit(OpCodes.Stsfld, _box);
            il.Emit(OpCodes.Ldsflda, _boxShared);
            il.Emit(OpCodes.Initobj, pair);
            il.Emit(OpCodes.Ret);
            return [pair, node, box, state];
        }

        private static MethodBuilder DefineIdentity(TypeBuilder programs)
        {
            var method = programs.DefineMethod("Identity", MethodAttributes.Public | MethodAttributes.Static);
            var parameter = method.DefineGenericParameters("T")[0];
            method.SetReturnType(parameter);
            method.SetParameters(parameter.MakeByRefType());
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldobj, parameter);
            il.Emit(OpCodes.Ret);
            return method;
        }

        private void EmitMethod(MethodBuilder method)
        {
            _il = method.GetILGenerator();
            _numbers.Clear();
            for (var i = 0; i < 4; i++)
            {
                _numbers.Add(_il.DeclareLocal(typeof(int)));
            }

            _long1 = _il.DeclareLocal(typeof(long));
            _pair1 = _il.DeclareLocal(_pairType);
            _loops = 0;

            // Some methods loop to their first instruction
            var start = _il.DefineLabel();
            _il.MarkLabel(start);
            var hasFuel = _il.DefineLabel();
            _il.Emit(OpCodes.Ldsfld, _fuel);
            _il.Emit(OpCodes.Ldc_I4_1);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Stsfld, _fuel);
            _il.Emit(OpCodes.Ldc_I4_0);
            _il.Emit(OpCodes.Bge, hasFuel);
            _il.Emit(OpCodes.Ldc_I4_M1);
            _il.Emit(OpCodes.Ret);
            _il.MarkLabel(hasFuel);

            EmitBlock(depth: 3);
            if (_random.Next(3) == 0)
            {
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldc_I4_1);
                _il.Emit(OpCodes.Sub);
                _il.Emit(OpCodes.Starg_S, (byte)0);
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldc_I4_0);
                _il.Emit(OpCodes.Bgt, start);
            }

            EmitNumber(depth: 3);
            if (_methods.Count > 0 && _random.Next(3) == 0)
            {
                _il.Emit(OpCodes.Tailcall);
                _il.Emit(OpCodes.Call, Pick(_methods));
            }

            _il.Emit(OpCodes.Ret);
        }

        private void EmitBlock(int depth)
        {
            for (var i = _random.Next(1, 5); i > 0; i--)
            {
                EmitStatement(depth);
            }
        }

        private void EmitStatement(int depth)
        {
            switch (_random.Next(depth > 0 ? 17 : 10))
            {
                case 0:
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Stloc, Pick(_numbers));
                    break;

                case 1:
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Stsfld, _number);
                    break;

                case 2:
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Volatile);
                    _il.Emit(OpCodes.Stsfld, _volatile);
                    break;

                case 3:
                    EmitNode();
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Stfld, _value);
                    break;

                case 4:
                    _il.Emit(OpCodes.Ldsfld, _array);
                    EmitIndex(depth);
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Stelem_I4);
                    break;

                case 5:
                    EmitLong(depth);
                    if (_random.Next(2) == 0)
                    {
                        _il.Emit(OpCodes.Stloc, _long1);
                    }
                    else
                    {
                        _il.Emit(OpCodes.Stsfld, _long);
                    }

                    break;

                case 6:
                    EmitPairAddress(depth);
                    EmitPair(depth);
                    _il.Emit(OpCodes.Stobj, _pairType);
                    break;

                case 7:
                    EmitPairAddress(depth);
                    EmitPairAddress(depth);
                    _il.Emit(OpCodes.Cpobj, _pairType);
                    break;

                case 8:
                    EmitPairAddress(depth);
                    EmitNumber(depth);
                    _il.Emit(OpCodes.Stfld, _left);
                    break;

                case 9:
                    EmitPairAddress(depth);
                    _il.Emit(OpCodes.Ldflda, _right);
                    EmitLong(depth);
                    _il.Emit(OpCodes.Unaligned, (byte)4);
                    _il.Emit(OpCodes.Stind_I8);
                    break;

                case 10:
                    EmitCondition(depth);
                    break;

                case 11 when _loops < 2:
                    EmitLoop(depth);
                    break;

                case 12:
                    EmitSwitch(depth);
                    break;

                case 13 when !_isInHandler:
                    _il.BeginExceptionBlock();
                    EmitThrowingBlock(depth);
                    _il.BeginCatchBlock(typeof(Exception));
                    _il.Emit(OpCodes.Pop);
                    EmitHandler(depth - 1);
                    _il.EndExceptionBlock();
                    break;

                case 14 when !_isInHandler:
                    _il.BeginExceptionBlock();
                    EmitThrowingBlock(depth);
                    _il.BeginFinallyBlock();
                    EmitHandler(depth - 1);
                    _il.EndExceptionBlock();
                    break;

                case 15 when !_isInHandler:
                    _il.BeginExceptionBlock();
                    EmitThrowingBlock(depth);
                    _il.BeginExceptFilterBlock();
                    _il.Emit(OpCodes.Pop);
                    EmitNumber(depth: 1);
                    _il.Emit(OpCodes.Ldc_I4_1);
                    _il.Emit(OpCodes.And);
                    _il.BeginCatchBlock(null);
                    _il.Emit(OpCodes.Pop);
                    EmitHandler(depth - 1);
                    _il.EndExceptionBlock();
                    break;

                default:
                    _il.Emit(OpCodes.Nop);
                    break;
            }
        }

        /// <summary>Without any other exception block: ILGenerator writes them after the one that contains them, which is not valid.</summary>
        private void EmitHandler(int depth)
        {
            _isInHandler = true;
            EmitBlock(depth);
            _isInHandler = false;
        }

        private void EmitThrowingBlock(int depth)
        {
            EmitBlock(depth - 1);
            if (_random.Next(2) == 0)
            {
                EmitNumber(depth - 1);
                var end = _il.DefineLabel();
                _il.Emit(OpCodes.Brfalse, end);
                _il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([])!);
                _il.Emit(OpCodes.Throw);
                _il.MarkLabel(end);
            }
        }

        private void EmitCondition(int depth)
        {
            Label otherwise = _il.DefineLabel(), end = _il.DefineLabel();
            EmitNumber(depth - 1);
            EmitNumber(depth - 1);
            _il.Emit(Pick([OpCodes.Beq, OpCodes.Blt, OpCodes.Bge_Un, OpCodes.Bne_Un]), otherwise);
            EmitBlock(depth - 1);
            _il.Emit(OpCodes.Br, end);
            _il.MarkLabel(otherwise);
            EmitBlock(depth - 1);
            _il.MarkLabel(end);
        }

        private void EmitLoop(int depth)
        {
            _loops++;
            var counter = _il.DeclareLocal(typeof(int));
            _il.Emit(OpCodes.Ldc_I4, _random.Next(1, 4));
            _il.Emit(OpCodes.Stloc, counter);
            var start = _il.DefineLabel();
            _il.MarkLabel(start);
            EmitBlock(depth - 1);
            _il.Emit(OpCodes.Ldloc, counter);
            _il.Emit(OpCodes.Ldc_I4_1);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Stloc, counter);
            _il.Emit(OpCodes.Brtrue, start);
            _loops--;
        }

        private void EmitSwitch(int depth)
        {
            var cases = new Label[_random.Next(1, 4)];
            for (var i = 0; i < cases.Length; i++)
            {
                cases[i] = _il.DefineLabel();
            }

            var end = _il.DefineLabel();
            EmitIndex(depth - 1);
            _il.Emit(OpCodes.Switch, cases);
            _il.Emit(OpCodes.Br, end);
            foreach (var label in cases)
            {
                _il.MarkLabel(label); // The previous case continues here
                EmitStatement(depth - 1);
            }

            _il.MarkLabel(end);
        }

        private void EmitNumber(int depth)
        {
            switch (_random.Next(depth > 0 ? 17 : 5))
            {
                case 0:
                    _il.Emit(OpCodes.Ldc_I4, _random.Next(-3, 10));
                    break;

                case 1:
                    _il.Emit(OpCodes.Ldloc, Pick(_numbers));
                    break;

                case 2:
                    _il.Emit(OpCodes.Ldsfld, _number);
                    break;

                case 3:
                    _il.Emit(OpCodes.Ldarg_0);
                    break;

                case 4:
                    _il.Emit(OpCodes.Volatile);
                    _il.Emit(OpCodes.Ldsfld, _volatile);
                    break;

                case 5 or 6 or 7:
                    EmitNumber(depth - 1);
                    EmitNumber(depth - 1);
                    _il.Emit(Pick([OpCodes.Add, OpCodes.Sub, OpCodes.Mul, OpCodes.Xor, OpCodes.And, OpCodes.Or, OpCodes.Ceq, OpCodes.Clt, OpCodes.Rem_Un, OpCodes.Div_Un, OpCodes.Add_Ovf]));
                    break;

                case 8:
                    EmitNode();
                    _il.Emit(OpCodes.Ldfld, _value);
                    break;

                case 9:
                    EmitNode();
                    _il.Emit(OpCodes.Ldflda, _pair);
                    _il.Emit(OpCodes.Ldfld, _left);
                    break;

                case 10:
                    _il.Emit(OpCodes.Ldsfld, _array);
                    EmitIndex(depth - 1);
                    _il.Emit(OpCodes.Ldelem_I4);
                    break;

                case 11:
                    _il.Emit(OpCodes.Ldsfld, _array);
                    EmitIndex(depth - 1);
                    _il.Emit(OpCodes.Ldelema, typeof(int));
                    _il.Emit(OpCodes.Call, _identity.MakeGenericMethod(typeof(int)));
                    break;

                case 12:
                    EmitPair(depth - 1);
                    _il.Emit(OpCodes.Ldfld, _left);
                    break;

                case 13:
                    EmitLong(depth - 1);
                    _il.Emit(OpCodes.Conv_I4);
                    break;

                case 14 when _methods.Count > 0:
                    EmitNumber(depth - 1);
                    _il.Emit(OpCodes.Ldc_I4_3);
                    _il.Emit(OpCodes.And);
                    _il.Emit(OpCodes.Call, Pick(_methods));
                    break;

                case 15:
                    _il.Emit(OpCodes.Ldsflda, _number);
                    _il.Emit(OpCodes.Unaligned, (byte)1);
                    _il.Emit(OpCodes.Volatile);
                    _il.Emit(OpCodes.Ldind_I4);
                    break;

                default:
                    EmitNumber(depth - 1);
                    _il.Emit(OpCodes.Dup);
                    _il.Emit(OpCodes.Stloc, Pick(_numbers));
                    break;
            }
        }

        private void EmitLong(int depth)
        {
            switch (_random.Next(5))
            {
                case 0:
                    _il.Emit(OpCodes.Ldloc, _long1);
                    break;

                case 1:
                    _il.Emit(OpCodes.Ldsfld, _long);
                    break;

                case 2:
                    EmitPairAddress(depth - 1);
                    _il.Emit(OpCodes.Ldfld, _right);
                    break;

                case 3:
                    _il.Emit(OpCodes.Ldc_I8, _random.NextInt64(-9, 1L << 40));
                    break;

                default:
                    EmitNumber(depth - 1);
                    _il.Emit(OpCodes.Conv_I8);
                    break;
            }
        }

        private void EmitPair(int depth)
        {
            switch (_random.Next(5))
            {
                case 0:
                    _il.Emit(OpCodes.Ldloc, _pair1);
                    break;

                case 1:
                    _il.Emit(OpCodes.Ldsfld, _box);
                    _il.Emit(OpCodes.Ldfld, _boxValue);
                    break;

                case 2:
                    _il.Emit(OpCodes.Ldsfld, _boxShared);
                    break;

                case 3:
                    EmitPairAddress(depth - 1);
                    _il.Emit(OpCodes.Call, _identity.MakeGenericMethod(_pairType));
                    break;

                default:
                    _il.Emit(OpCodes.Ldsfld, _pairs);
                    EmitIndex(depth - 1);
                    _il.Emit(OpCodes.Ldelem, _pairType);
                    break;
            }
        }

        private void EmitPairAddress(int depth)
        {
            switch (_random.Next(5))
            {
                case 0:
                    _il.Emit(OpCodes.Ldloca, _pair1);
                    break;

                case 1:
                    _il.Emit(OpCodes.Ldsfld, _box);
                    _il.Emit(OpCodes.Ldflda, _boxValue);
                    break;

                case 2:
                    _il.Emit(OpCodes.Ldsflda, _boxShared);
                    break;

                case 3:
                    EmitNode();
                    _il.Emit(OpCodes.Ldflda, _pair);
                    break;

                default:
                    _il.Emit(OpCodes.Ldsfld, _pairs);
                    EmitIndex(depth - 1);
                    _il.Emit(OpCodes.Ldelema, _pairType);
                    break;
            }
        }

        /// <summary>The index can be out of the array, and a node can be null.</summary>
        private void EmitIndex(int depth)
        {
            EmitNumber(Math.Max(0, depth - 1));
            _il.Emit(OpCodes.Ldc_I4, _random.Next(20) == 0 ? 15 : 7);
            _il.Emit(OpCodes.And);
        }

        private void EmitNode()
        {
            _il.Emit(OpCodes.Ldsfld, _node);
            for (var i = _random.Next(20) switch { 0 => 2, < 8 => 1, _ => 0 }; i > 0; i--)
            {
                _il.Emit(OpCodes.Ldfld, _next);
            }
        }

        private T Pick<T>(IReadOnlyList<T> values) => values[_random.Next(values.Count)];
#pragma warning restore CA5394
    }
}
