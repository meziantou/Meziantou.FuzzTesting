using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting;
using Label = SelfFuzz.IlMethodWriter.Label;

namespace SelfFuzz;

/// <summary>
/// Generates a method with valid IL from the bytes of an input: statements that start and end with an empty evaluation stack,
/// made of expressions that leave one value on it. Once the input is exhausted, the zeros give the simplest ones.
/// </summary>
internal sealed class IlMethodGenerator
{
    private const int MaxNodes = 150;
    private const int MaxDepth = 6;
    private const int ArrayLength = 4;

    private static readonly string[] Strings = ["", "a", "abc", "12", "v\u00E9lo", "a longer string"];

    private readonly IlProgram _program;
    private readonly FuzzInput _input;
    private readonly int _function;
    private readonly bool _isMain;
    private readonly bool _isInstance;
    private readonly byte _forms;
    private readonly IlMethodWriter _il;
    private readonly List<Action<SignatureTypeEncoder>> _locals = [];
    private readonly Label _end = new();
    private readonly Stack<Loop> _loops = [];

    // The locals: two of the types that are often used
    private readonly int[] _ints;
    private readonly int[] _longs;
    private readonly int _double;
    private readonly int _string;
    private readonly int _array;
    private readonly int _object;
    private readonly int _enum;
    private readonly int _struct;
    private readonly int _result;

    private int _nodes;
    private int _emitted;
    private int _tryDepth;

    // A finally, a fault or a filter can't be left
    private int _closedDepth;

    /// <param name="program">The assembly of the method.</param>
    /// <param name="input">The bytes that make the choices.</param>
    /// <param name="function">The index of the function, or -1 for <c>Main</c>.</param>
    public IlMethodGenerator(IlProgram program, FuzzInput input, int function)
    {
        _program = program;
        _input = input;
        _function = function;
        _isMain = function < 0;
        _isInstance = function % 2 > 0;

        var options = input.ReadByte();
        _forms = input.ReadByte();
        _il = new IlMethodWriter { ShortBranches = (options & 1) != 0 };

        // More than 256 locals: the ones after need the long forms
        var padding = (options & 6) == 6 ? 253 : 0;
        for (var i = 0; i < padding; i++)
        {
            _locals.Add(IlTypes.Int32);
        }

        _ints = [AddLocal(IlTypes.Int32), AddLocal(IlTypes.Int32)];
        _longs = [AddLocal(IlTypes.Int64), AddLocal(IlTypes.Int64)];
        _double = AddLocal(IlTypes.Double);
        _string = AddLocal(IlTypes.String);
        _array = AddLocal(IlTypes.Array);
        _object = AddLocal(IlTypes.Program);
        _enum = AddLocal(IlTypes.Enum);
        _struct = AddLocal(IlTypes.Struct);
        _result = AddLocal(_isMain ? IlTypes.Int64 : IlTypes.Int32);
    }

    private int Arguments => _isInstance ? 1 : 0;

    public IlMethodWriter Generate(out StandaloneSignatureHandle locals)
    {
        if (_isMain)
        {
            Constant(ArrayLength);
            Emit(ILOpCode.Newarr, 0, _program.Int32);
            Emit(ILOpCode.Stsfld, -1, IlProgram.StaticArray);
        }

        Emit(ILOpCode.Ldsfld, 1, IlProgram.StaticArray);
        StoreLocal(_array);
        if (_isInstance)
        {
            LoadArgument(0);
        }
        else
        {
            Emit(ILOpCode.Newobj, 1, IlProgram.Constructor);
        }

        StoreLocal(_object);
        LoadArgument(Arguments);
        StoreLocal(_ints[0]);
        LoadArgument(Arguments + 1);
        StoreLocal(_longs[0]);
        UseFuel();

        Block(depth: 0);

        Value(_isMain ? IlType.Int64 : IlType.Int32);
        StoreLocal(_result);
        _il.Mark(_end);
        HashFields();
        LoadLocal(_result);
        Emit(ILOpCode.Ret, -1);
        locals = _program.GetLocals(_locals);
        return _il;
    }

    /// <summary>Adds the fields of the object and of the struct to the hash: a wrong value is seen even when no code reads it.</summary>
    private void HashFields()
    {
        Emit(ILOpCode.Ldsfld, 1, IlProgram.Hash);
        ReadOnlySpan<FieldDefinitionHandle> fields = [IlProgram.InstanceInt, IlProgram.InstanceLong, IlProgram.InstanceEnum, IlProgram.StructInt, IlProgram.StructLong];
        for (var i = 0; i < fields.Length; i++)
        {
            Emit(ILOpCode.Ldc_i8, 1, 31L);
            Emit(ILOpCode.Mul, -1);
            if (i < 3)
            {
                LoadLocal(_object);
            }
            else
            {
                LoadLocalAddress(_struct);
            }

            Emit(ILOpCode.Ldfld, 0, fields[i]);
            Emit(ILOpCode.Conv_i8, 0);
            Emit(ILOpCode.Add, -1);
        }

        Emit(ILOpCode.Stsfld, -1, IlProgram.Hash);
    }

    // ---- Statements ----

    private void Block(int depth)
    {
        for (var count = _input.ReadByte() % 6; count >= 0 && _nodes < MaxNodes; count--)
        {
            Statement(depth);
        }
    }

    private void Statement(int depth)
    {
        _nodes++;
        var choice = _input.ReadByte();
        if (depth >= MaxDepth)
        {
            choice %= 12;
        }

        switch (choice % 24)
        {
            case 0:
                Value(IlType.Int32);
                StoreLocal(_ints[choice / 24 % 2]);
                break;

            case 1:
                Value(IlType.Int64);
                StoreLocal(_longs[choice / 24 % 2]);
                break;

            case 2:
                Value(IlType.Double);
                StoreLocal(_double);
                break;

            case 3:
                Value(IlType.String);
                StoreLocal(_string);
                break;

            case 4:
                Value(choice >= 128 ? IlType.Int32 : IlType.Int64);
                StoreArgument(Arguments + (choice >= 128 ? 0 : 1));
                break;

            case 5: // Hash = (Hash * 31) + value
                Emit(ILOpCode.Ldsfld, 1, IlProgram.Hash);
                Emit(ILOpCode.Ldc_i8, 1, 31L);
                Emit(ILOpCode.Mul, -1);
                Value(IlType.Int64);
                Emit(ILOpCode.Add, -1);
                Emit(ILOpCode.Stsfld, -1, IlProgram.Hash);
                break;

            case 6: // array[index] = value
                LoadLocal(_array);
                Index();
                Value(IlType.Int32);
                Emit(ILOpCode.Stelem_i4, -3);
                break;

            case 7: // object.field = value
                LoadLocal(_object);
                Value(choice >= 128 ? IlType.Int32 : IlType.Int64);
                Emit(ILOpCode.Stfld, -2, choice >= 128 ? IlProgram.InstanceInt : IlProgram.InstanceLong);
                break;

            case 8:
                StoreEnum(choice / 24 % 3);
                break;

            case 9: // struct.field = value
                LoadLocalAddress(_struct);
                Value(choice >= 128 ? IlType.Int32 : IlType.Int64);
                Emit(ILOpCode.Stfld, -2, choice >= 128 ? IlProgram.StructInt : IlProgram.StructLong);
                break;

            case 10:
                Value(choice >= 128 ? IlType.Int32 : IlType.Int64);
                Emit(ILOpCode.Stsfld, -1, choice >= 128 ? IlProgram.StaticInt : IlProgram.StaticLong);
                break;

            case 11: // A counter: local++, or local = local++
                var local = _ints[choice / 24 % 2];
                LoadLocal(local);
                if (choice >= 128)
                {
                    Emit(ILOpCode.Dup, 1);
                }

                Constant(1);
                Emit(ILOpCode.Add, -1);
                StoreLocal(local);
                if (choice >= 128)
                {
                    Emit(ILOpCode.Pop, -1);
                }

                break;

            case 12 or 13:
                If(depth, hasElse: choice >= 128);
                break;

            case 14 or 15:
                While(depth, testFirst: choice >= 128);
                break;

            case 16:
                Switch(depth);
                break;

            case 17:
                Try(depth, ExceptionRegionKind.Catch);
                break;

            case 18:
                Try(depth, ExceptionRegionKind.Finally);
                break;

            case 19:
                Try(depth, ExceptionRegionKind.Filter);
                break;

            case 20:
                Try(depth, ExceptionRegionKind.Fault);
                break;

            case 21:
                Throw(Strings[choice / 24 % Strings.Length], skippable: true);
                break;

            case 22:
                Exit(choice);
                break;

            default: // *(&array[index]) = value, or *(&local) = value
                if (choice >= 128)
                {
                    LoadLocal(_array);
                    Index();
                    Emit(ILOpCode.Ldelema, -1, _program.Int32);
                }
                else
                {
                    LoadLocalAddress(_ints[1]);
                }

                Value(IlType.Int32);
                Emit(ILOpCode.Stind_i4, -2);
                break;
        }
    }

    private void StoreEnum(int target)
    {
        if (target == 0)
        {
            LoadLocal(_object);
        }

        Value(IlType.Int32);
        Constant(3);
        Emit(ILOpCode.And, -1);
        switch (target)
        {
            case 0:
                Emit(ILOpCode.Stfld, -2, IlProgram.InstanceEnum);
                break;
            case 1:
                Emit(ILOpCode.Stsfld, -1, IlProgram.StaticEnum);
                break;
            default:
                StoreLocal(_enum);
                break;
        }
    }

    private void If(int depth, bool hasElse)
    {
        var otherwise = new Label();
        var end = new Label();
        Branch(otherwise);
        Block(depth + 1);
        if (hasElse)
        {
            Emit(ILOpCode.Br, 0, end);
        }

        _il.Mark(otherwise);
        if (hasElse)
        {
            Block(depth + 1);
            _il.Mark(end);
        }
    }

    private void While(int depth, bool testFirst)
    {
        // The counter is above the locals of the statements, that can't change it: the loop ends
        var counter = AddLocal(IlTypes.Int32);
        var loop = new Loop(new Label(), new Label(), _tryDepth);
        var body = new Label();
        Constant(_input.ReadByte() % 5);
        StoreLocal(counter);
        if (testFirst)
        {
            Emit(ILOpCode.Br, 0, loop.Continue);
        }

        _il.Mark(body);
        UseFuel();
        _loops.Push(loop);
        Block(depth + 1);
        _loops.Pop();

        _il.Mark(loop.Continue);
        LoadLocal(counter);
        Constant(1);
        Emit(ILOpCode.Sub, -1);
        Emit(ILOpCode.Dup, 1);
        StoreLocal(counter);
        Constant(0);
        Emit(ILOpCode.Bgt, -2, body);
        _il.Mark(loop.Break);
    }

    private void Switch(int depth)
    {
        var cases = new Label[_input.ReadByte() % 5];
        for (var i = 0; i < cases.Length; i++)
        {
            // Two cases can have the same target
            cases[i] = i > 0 && _input.ReadByte() % 4 == 3 ? cases[i - 1] : new Label();
        }

        var end = new Label();
        Value(IlType.Int32);
        Emit(ILOpCode.Switch, -1, cases);
        Block(depth + 1);
        foreach (var label in cases.Distinct())
        {
            Emit(ILOpCode.Br, 0, end);
            _il.Mark(label);
            Block(depth + 1);
        }

        _il.Mark(end);
    }

    private void Try(int depth, ExceptionRegionKind kind)
    {
        var tryStart = new Label();
        var tryEnd = new Label();
        var handlerStart = new Label();
        var handlerEnd = new Label();
        Label? filterStart = null;
        EntityHandle catchType = default;

        _il.Mark(tryStart);
        _tryDepth++;
        Block(depth + 1);
        Emit(ILOpCode.Leave, 0, handlerEnd);
        _il.Mark(tryEnd);

        var closedDepth = _closedDepth;
        if (kind is ExceptionRegionKind.Filter)
        {
            _closedDepth = _tryDepth;
            filterStart = new Label();
            _il.Mark(filterStart);
            _il.Depth = 0;
            TakeException();
            Value(IlType.Int32);
            Constant(0);
            Emit(ILOpCode.Cgt_un, -1);
            Emit(ILOpCode.Endfilter, -1);
            _closedDepth = closedDepth;
        }

        _il.Mark(handlerStart);
        _il.Depth = 0;
        if (kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter)
        {
            if (kind is ExceptionRegionKind.Catch)
            {
                catchType = (_input.ReadByte() % 3) switch
                {
                    0 => _program.Exception,
                    1 => _program.DivideByZero,
                    _ => _program.InvalidOperation,
                };
            }

            TakeException();
            Block(depth + 1);
            if (_input.ReadByte() % 8 == 7)
            {
                Emit(ILOpCode.Rethrow, 0);
            }
            else
            {
                Emit(ILOpCode.Leave, 0, handlerEnd);
            }
        }
        else
        {
            _closedDepth = _tryDepth;
            Block(depth + 1);
            Emit(ILOpCode.Endfinally, 0);
            _closedDepth = closedDepth;
        }

        _tryDepth--;
        _il.Mark(handlerEnd);
        _il.AddRegion(kind, tryStart, tryEnd, handlerStart, handlerEnd, catchType, filterStart);
    }

    /// <summary>The start of a catch or a filter: the exception is on the stack.</summary>
    private void TakeException()
    {
        _il.Depth = 1;
        if (_input.ReadByte() % 2 == 0)
        {
            Emit(ILOpCode.Pop, -1);
            return;
        }

        Emit(ILOpCode.Callvirt, 0, _program.GetMethod(_program.Exception, "get_Message", isInstance: true, type => type.Type().String()));
        StoreLocal(_string);
    }

    private void Throw(string message, bool skippable)
    {
        var skip = new Label();
        if (skippable)
        {
            Branch(skip);
        }

        Emit(ILOpCode.Ldstr, 1, _program.GetString(message));
        Emit(ILOpCode.Newobj, 0, _program.GetMethod(_program.InvalidOperation, ".ctor", isInstance: true, type => type.Void(), IlTypes.String));
        Emit(ILOpCode.Throw, -1);
        _il.Mark(skip);
    }

    /// <summary><c>if (condition) return value;</c>, <c>break</c> or <c>continue</c></summary>
    private void Exit(int choice)
    {
        var loop = _loops.Count > 0 && _loops.Peek().TryDepth >= _closedDepth && choice < 160 ? _loops.Peek() : null;
        if (loop is null && _closedDepth > 0)
            return;

        var skip = new Label();
        Branch(skip);
        var target = _end;
        var targetDepth = 0;
        if (loop is null)
        {
            Value(_isMain ? IlType.Int64 : IlType.Int32);
            StoreLocal(_result);
        }
        else
        {
            target = choice < 80 ? loop.Break : loop.Continue;
            targetDepth = loop.TryDepth;
        }

        Emit(targetDepth == _tryDepth ? ILOpCode.Br : ILOpCode.Leave, 0, target);
        _il.Mark(skip);
    }

    /// <summary>Limits the time of the program: it throws when there is nothing left.</summary>
    private void UseFuel()
    {
        var enough = new Label();
        Emit(ILOpCode.Ldsfld, 1, IlProgram.Fuel);
        Constant(1);
        Emit(ILOpCode.Sub, -1);
        Emit(ILOpCode.Dup, 1);
        Emit(ILOpCode.Stsfld, -1, IlProgram.Fuel);
        Emit(ILOpCode.Ldc_i4_0, 1);
        Emit(ILOpCode.Bgt, -2, enough);
        Throw("fuel", skippable: false);
        _il.Mark(enough);
    }

    // ---- Expressions ----

    /// <summary>A branch to the label when a condition is false.</summary>
    private void Branch(Label target)
    {
        var choice = _input.ReadByte();
        switch (choice % 4)
        {
            case 0:
                Value(IlType.Int32);
                Emit(choice >= 128 ? ILOpCode.Brtrue : ILOpCode.Brfalse, -1, target);
                break;

            case 1:
                Value(choice >= 128 ? IlType.Int64 : IlType.String);
                Emit(ILOpCode.Brfalse, -1, target);
                break;

            default:
                var type = (choice / 4 % 3) switch { 0 => IlType.Int32, 1 => IlType.Int64, _ => IlType.Double };
                Value(type);
                Value(type);
                ReadOnlySpan<ILOpCode> codes = [ILOpCode.Beq, ILOpCode.Bne_un, ILOpCode.Blt, ILOpCode.Blt_un, ILOpCode.Ble, ILOpCode.Ble_un, ILOpCode.Bgt, ILOpCode.Bgt_un, ILOpCode.Bge, ILOpCode.Bge_un];
                Emit(codes[choice / 12 % codes.Length], -2, target);
                break;
        }
    }

    private void Index()
    {
        // One index out of 5 is not in the array
        Value(IlType.Int32, MaxDepth - 1);
        Constant(ArrayLength + 1);
        Emit(ILOpCode.Rem_un, -1);
    }

    private void Value(IlType type, int depth = 0)
    {
        _nodes++;
        var choice = depth >= MaxDepth || _nodes >= MaxNodes ? 0 : _input.ReadByte();
        if (choice % 16 == 15)
        {
            Conditional(type, depth);
            return;
        }

        if (choice % 16 == 14)
        {
            // Id<T>(value)
            Value(type, depth + 1);
            Emit(ILOpCode.Call, 0, _program.GetIdentity(GetSignature(type)));
            return;
        }

        switch (type)
        {
            case IlType.Int32:
                Int32(choice, depth);
                break;
            case IlType.Int64:
                Int64(choice, depth);
                break;
            case IlType.Double:
                Double(choice, depth);
                break;
            default:
                String(choice, depth);
                break;
        }
    }

    /// <summary><c>condition ? value1 : value2</c>: branches with values on the stack.</summary>
    private void Conditional(IlType type, int depth)
    {
        var otherwise = new Label();
        var end = new Label();
        Value(IlType.Int32, depth + 1);
        Emit(ILOpCode.Brfalse, -1, otherwise);
        Value(type, depth + 1);
        Emit(ILOpCode.Br, 0, end);
        _il.Depth--;
        _il.Mark(otherwise);
        Value(type, depth + 1);
        _il.Mark(end);
    }

    private void Int32(int choice, int depth)
    {
        var operation = choice / 16;
        switch (choice % 16)
        {
            case 0:
                Constant(operation < 12 ? _input.ReadSByte() : _input.ReadInt32());
                break;

            case 1:
                LoadLocal(_ints[operation % 2]);
                break;

            case 2:
                LoadArgument(Arguments);
                break;

            case 3 or 4:
                ReadOnlySpan<ILOpCode> codes =
                [
                    ILOpCode.Add, ILOpCode.Sub, ILOpCode.Mul, ILOpCode.And, ILOpCode.Or, ILOpCode.Xor, ILOpCode.Div, ILOpCode.Div_un, ILOpCode.Rem, ILOpCode.Rem_un,
                    ILOpCode.Add_ovf, ILOpCode.Add_ovf_un, ILOpCode.Sub_ovf, ILOpCode.Sub_ovf_un, ILOpCode.Mul_ovf, ILOpCode.Mul_ovf_un,
                ];
                Value(IlType.Int32, depth + 1);
                Value(IlType.Int32, depth + 1);
                Emit(codes[operation], -1);
                break;

            case 5:
                Value(IlType.Int32, depth + 1);
                Shift(operation, mask: 31, depth);
                break;

            case 6:
                Value(IlType.Int32, depth + 1);
                ReadOnlySpan<ILOpCode> unary = [ILOpCode.Neg, ILOpCode.Not, ILOpCode.Conv_i1, ILOpCode.Conv_u1, ILOpCode.Conv_i2, ILOpCode.Conv_u2, ILOpCode.Conv_ovf_i1, ILOpCode.Conv_ovf_u2_un];
                Emit(unary[operation % unary.Length], 0);
                break;

            case 7:
                var type = (operation % 3) switch { 0 => IlType.Int32, 1 => IlType.Int64, _ => IlType.Double };
                ReadOnlySpan<ILOpCode> comparisons = [ILOpCode.Ceq, ILOpCode.Clt, ILOpCode.Clt_un, ILOpCode.Cgt, ILOpCode.Cgt_un];
                Value(type, depth + 1);
                Value(type, depth + 1);
                Emit(comparisons[operation % comparisons.Length], -1);
                break;

            case 8:
                Value(IlType.Int64, depth + 1);
                ReadOnlySpan<ILOpCode> conversions = [ILOpCode.Conv_i4, ILOpCode.Conv_u4, ILOpCode.Conv_u1, ILOpCode.Conv_i2, ILOpCode.Conv_ovf_i4, ILOpCode.Conv_ovf_u4, ILOpCode.Conv_ovf_i4_un];
                Emit(conversions[operation % conversions.Length], 0);
                break;

            case 9:
                LoadLocal(_array);
                Index();
                if (operation % 2 == 0)
                {
                    Emit(ILOpCode.Ldelem_i4, -1);
                }
                else
                {
                    Emit(ILOpCode.Ldelema, -1, _program.Int32);
                    Emit(ILOpCode.Ldind_i4, 0);
                }

                break;

            case 10:
                LoadInt32Field(operation % 6);
                break;

            case 11:
                StringToInt32(operation, depth);
                break;

            case 12:
                Function(operation, depth);
                break;

            default: // Math, or a copy with dup
                if (operation % 2 == 0)
                {
                    Value(IlType.Int32, depth + 1);
                    Emit(ILOpCode.Dup, 1);
                    StoreLocal(_ints[operation / 2 % 2]);
                    break;
                }

                MathFunction(IlTypes.Int32, IlType.Int32, operation / 2, depth);
                break;
        }
    }

    private void LoadInt32Field(int field)
    {
        switch (field)
        {
            case 0:
                LoadLocal(_object);
                Emit(ILOpCode.Ldfld, 0, IlProgram.InstanceInt);
                break;
            case 1:
                LoadLocal(_object);
                Emit(ILOpCode.Ldfld, 0, IlProgram.InstanceEnum);
                break;
            case 2:
                Emit(ILOpCode.Ldsfld, 1, IlProgram.StaticInt);
                break;
            case 3:
                Emit(ILOpCode.Ldsfld, 1, IlProgram.StaticEnum);
                break;
            case 4:
                LoadLocal(_enum);
                break;
            default:
                // The address of the struct, or its value
                if ((_forms & 1) != 0)
                {
                    LoadLocal(_struct);
                }
                else
                {
                    LoadLocalAddress(_struct);
                }

                Emit(ILOpCode.Ldfld, 0, IlProgram.StructInt);
                break;
        }
    }

    private void StringToInt32(int operation, int depth)
    {
        Value(IlType.String, depth + 1);
        switch (operation % 7)
        {
            case 0:
                Emit(ILOpCode.Callvirt, 0, _program.GetMethod(_program.String, "get_Length", isInstance: true, type => type.Type().Int32()));
                break;
            case 1:
                Value(IlType.Int32, depth + 1);
                Emit(ILOpCode.Callvirt, -1, _program.GetMethod(_program.String, "get_Chars", isInstance: true, type => type.Type().Char(), IlTypes.Int32));
                break;
            case 2:
                Value(IlType.String, depth + 1);
                Emit(ILOpCode.Call, -1, _program.GetMethod(_program.String, "op_Equality", isInstance: false, type => type.Type().Boolean(), IlTypes.String, IlTypes.String));
                break;
            case 3:
                Value(IlType.String, depth + 1);
                Emit(ILOpCode.Callvirt, -1, _program.GetMethod(_program.String, "Contains", isInstance: true, type => type.Type().Boolean(), IlTypes.String));
                break;
            case 4:
                Value(IlType.Int32, depth + 1);
                Emit(ILOpCode.Conv_u2, 0);
                Emit(ILOpCode.Callvirt, -1, _program.GetMethod(_program.String, "IndexOf", isInstance: true, type => type.Type().Int32(), IlTypes.Char));
                break;
            case 5:
                Emit(ILOpCode.Call, 0, _program.GetMethod(_program.Int32, "Parse", isInstance: false, type => type.Type().Int32(), IlTypes.String));
                break;
            default:
                // The out argument is the last one: "ldloca" right before the call
                LoadLocalAddress(_ints[1]);
                Emit(ILOpCode.Call, -1, _program.GetMethod(_program.Int32, "TryParse", isInstance: false, type => type.Type().Boolean(), IlTypes.String, IlTypes.Int32Reference));
                break;
        }
    }

    /// <summary>A call to one of the next functions.</summary>
    private void Function(int operation, int depth)
    {
        var function = _function + 1 + (operation % 2);
        if (function >= IlProgram.FunctionCount)
        {
            Value(IlType.Int32, depth + 1);
            Emit(ILOpCode.Conv_u2, 0);
            Emit(ILOpCode.Call, 0, _program.GetMethod(_program.Char, "IsAsciiDigit", isInstance: false, type => type.Type().Boolean(), IlTypes.Char));
            return;
        }

        var isInstance = function % 2 != 0;
        if (isInstance)
        {
            LoadLocal(_object);
        }

        Value(IlType.Int32, depth + 1);
        Value(IlType.Int64, depth + 1);
        Emit(operation >= 8 && isInstance ? ILOpCode.Callvirt : ILOpCode.Call, isInstance ? -2 : -1, IlProgram.GetFunction(function));
    }

    private void Int64(int choice, int depth)
    {
        var operation = choice / 16;
        switch (choice % 16)
        {
            case 0:
                Emit(ILOpCode.Ldc_i8, 1, operation < 12 ? _input.ReadSByte() : _input.ReadInt64());
                break;

            case 1:
                LoadLocal(_longs[operation % 2]);
                break;

            case 2:
                LoadArgument(Arguments + 1);
                break;

            case 3 or 4 or 5:
                ReadOnlySpan<ILOpCode> codes =
                [
                    ILOpCode.Add, ILOpCode.Sub, ILOpCode.Mul, ILOpCode.And, ILOpCode.Or, ILOpCode.Xor, ILOpCode.Div, ILOpCode.Div_un, ILOpCode.Rem, ILOpCode.Rem_un,
                    ILOpCode.Add_ovf, ILOpCode.Add_ovf_un, ILOpCode.Sub_ovf, ILOpCode.Sub_ovf_un, ILOpCode.Mul_ovf, ILOpCode.Mul_ovf_un,
                ];
                Value(IlType.Int64, depth + 1);
                Value(IlType.Int64, depth + 1);
                Emit(codes[operation], -1);
                break;

            case 6:
                Value(IlType.Int64, depth + 1);
                Shift(operation, mask: 63, depth);
                break;

            case 7:
                Value(IlType.Int64, depth + 1);
                Emit(operation % 2 == 0 ? ILOpCode.Neg : ILOpCode.Not, 0);
                break;

            case 8 or 9:
                Value(IlType.Int32, depth + 1);
                ReadOnlySpan<ILOpCode> conversions = [ILOpCode.Conv_i8, ILOpCode.Conv_u8, ILOpCode.Conv_ovf_u8, ILOpCode.Conv_ovf_i8_un];
                Emit(conversions[operation % conversions.Length], 0);
                break;

            case 10:
                Value(IlType.Double, depth + 1);
                Emit(operation % 2 == 0 ? ILOpCode.Conv_i8 : ILOpCode.Conv_ovf_i8, 0);
                break;

            case 11:
                switch (operation % 3)
                {
                    case 0:
                        LoadLocal(_object);
                        Emit(ILOpCode.Ldfld, 0, IlProgram.InstanceLong);
                        break;
                    case 1:
                        Emit(ILOpCode.Ldsfld, 1, IlProgram.StaticLong);
                        break;
                    default:
                        LoadLocalAddress(_struct);
                        Emit(ILOpCode.Ldfld, 0, IlProgram.StructLong);
                        break;
                }

                break;

            case 12:
                Value(IlType.Int64, depth + 1);
                Emit(ILOpCode.Dup, 1);
                StoreLocal(_longs[operation % 2]);
                break;

            default:
                MathFunction(IlTypes.Int64, IlType.Int64, operation, depth);
                break;
        }
    }

    private void Double(int choice, int depth)
    {
        var operation = choice / 16;
        switch (choice % 16)
        {
            case 0:
                Emit(ILOpCode.Ldc_r8, 1, operation < 12 ? _input.ReadSByte() / 2.0 : BitConverter.Int64BitsToDouble(_input.ReadInt64()));
                break;

            case 1 or 2 or 3:
                LoadLocal(_double);
                break;

            case 4 or 5 when _isMain:
                LoadArgument(2);
                break;

            case 6 or 7:
                Value(IlType.Int64, depth + 1);
                Emit(ILOpCode.Conv_r8, 0);
                break;

            case 8 or 9:
                Value(IlType.Int32, depth + 1);
                Emit(operation % 2 == 0 ? ILOpCode.Conv_r8 : ILOpCode.Conv_r_un, 0);
                if (operation % 2 != 0)
                {
                    Emit(ILOpCode.Conv_r8, 0);
                }

                break;

            default:
                ReadOnlySpan<ILOpCode> codes = [ILOpCode.Add, ILOpCode.Sub, ILOpCode.Mul, ILOpCode.Div, ILOpCode.Rem];
                Value(IlType.Double, depth + 1);
                Value(IlType.Double, depth + 1);
                Emit(codes[operation % codes.Length], -1);
                break;
        }
    }

    private void String(int choice, int depth)
    {
        var operation = choice / 16;
        switch (choice % 16)
        {
            case 0 or 1 or 2:
                Emit(ILOpCode.Ldstr, 1, _program.GetString(Strings[operation % Strings.Length]));
                break;

            case 3 or 4 or 5:
                LoadLocal(_string);
                break;

            case 6 or 7 when _isMain:
                LoadArgument(3);
                break;

            case 8:
                Emit(ILOpCode.Ldnull, 1);
                break;

            case 9 or 10:
                Value(IlType.String, depth + 1);
                Value(IlType.Int32, depth + 1);
                Emit(ILOpCode.Callvirt, -1, _program.GetMethod(_program.String, "Substring", isInstance: true, type => type.Type().String(), IlTypes.Int32));
                break;

            default:
                // Adds a constant: a string doesn't double in a loop
                Value(IlType.String, MaxDepth - 1);
                Emit(ILOpCode.Ldstr, 1, _program.GetString(Strings[operation % Strings.Length]));
                Emit(ILOpCode.Call, -1, _program.GetMethod(_program.String, "Concat", isInstance: false, type => type.Type().String(), IlTypes.String, IlTypes.String));
                break;
        }
    }

    private void Shift(int operation, int mask, int depth)
    {
        Value(IlType.Int32, depth + 1);
        Constant(mask);
        Emit(ILOpCode.And, -1);
        Emit((operation % 3) switch { 0 => ILOpCode.Shl, 1 => ILOpCode.Shr, _ => ILOpCode.Shr_un }, -1);
    }

    private void MathFunction(Action<SignatureTypeEncoder> signature, IlType type, int operation, int depth)
    {
        Value(type, depth + 1);
        switch (operation % 4)
        {
            case 0 or 1:
                Value(type, depth + 1);
                Emit(ILOpCode.Call, -1, _program.GetMethod(_program.Math, operation % 4 == 0 ? "Min" : "Max", isInstance: false, result => signature(result.Type()), signature, signature));
                break;
            case 2:
                Emit(ILOpCode.Call, 0, _program.GetMethod(_program.Math, "Abs", isInstance: false, result => signature(result.Type()), signature));
                break;
            default:
                Value(type, depth + 1);
                Value(type, depth + 1);
                Emit(ILOpCode.Call, -2, _program.GetMethod(_program.Math, "Clamp", isInstance: false, result => signature(result.Type()), signature, signature, signature));
                break;
        }
    }

    // ---- Instructions ----

    private void Emit(ILOpCode code, int stackChange, object? operand = null) => _il.Emit(code, stackChange, operand);

    private void Emit(ILOpCode code, int stackChange, TypeReferenceHandle type) => Emit(code, stackChange, MetadataTokens.GetToken(type));

    private void Emit(ILOpCode code, int stackChange, FieldDefinitionHandle field) => Emit(code, stackChange, MetadataTokens.GetToken(field));

    private void Emit(ILOpCode code, int stackChange, MethodDefinitionHandle method) => Emit(code, stackChange, MetadataTokens.GetToken(method));

    private void Emit(ILOpCode code, int stackChange, MemberReferenceHandle method) => Emit(code, stackChange, MetadataTokens.GetToken(method));

    private void Emit(ILOpCode code, int stackChange, MethodSpecificationHandle method) => Emit(code, stackChange, MetadataTokens.GetToken(method));

    private void Constant(int value)
    {
        if (value is >= -1 and <= 8 && UseShortForm())
        {
            Emit((ILOpCode)((int)ILOpCode.Ldc_i4_0 + value), 1);
        }
        else if (value is >= sbyte.MinValue and <= sbyte.MaxValue && UseShortForm())
        {
            Emit(ILOpCode.Ldc_i4_s, 1, (sbyte)value);
        }
        else
        {
            Emit(ILOpCode.Ldc_i4, 1, value);
        }
    }

    private void LoadLocal(int index) => Variable(index, 1, ILOpCode.Ldloc_0, ILOpCode.Ldloc_s, ILOpCode.Ldloc);

    private void StoreLocal(int index) => Variable(index, -1, ILOpCode.Stloc_0, ILOpCode.Stloc_s, ILOpCode.Stloc);

    private void LoadArgument(int index) => Variable(index, 1, ILOpCode.Ldarg_0, ILOpCode.Ldarg_s, ILOpCode.Ldarg);

    private void StoreArgument(int index) => Variable(index, -1, null, ILOpCode.Starg_s, ILOpCode.Starg);

    private void LoadLocalAddress(int index) => Variable(index, 1, null, ILOpCode.Ldloca_s, ILOpCode.Ldloca);

    private void Variable(int index, int stackChange, ILOpCode? first, ILOpCode shortForm, ILOpCode longForm)
    {
        if (first is { } code && index <= 3 && UseShortForm())
        {
            Emit((ILOpCode)((int)code + index), stackChange);
        }
        else if (index <= byte.MaxValue && UseShortForm())
        {
            Emit(shortForm, stackChange, (byte)index);
        }
        else
        {
            Emit(longForm, stackChange, (ushort)index);
        }
    }

    /// <summary>Mixes the forms of the instructions, that compilers never do.</summary>
    private bool UseShortForm() => (_forms >> (_emitted++ % 8) & 1) == 0;

    private int AddLocal(Action<SignatureTypeEncoder> type)
    {
        _locals.Add(type);
        return _locals.Count - 1;
    }

    private static Action<SignatureTypeEncoder> GetSignature(IlType type) => type switch
    {
        IlType.Int32 => IlTypes.Int32,
        IlType.Int64 => IlTypes.Int64,
        IlType.Double => IlTypes.Double,
        _ => IlTypes.String,
    };

    private enum IlType
    {
        Int32,
        Int64,
        Double,
        String,
    }

    private sealed record Loop(Label Continue, Label Break, int TryDepth);
}
