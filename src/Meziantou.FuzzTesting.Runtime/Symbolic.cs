using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Hooks called by code instrumented for concolic execution. Alongside the concrete execution, they keep a shadow of
/// the evaluation stack, the arguments and the locals of each method: the symbolic expression of each value computed
/// from the input (0 for a value that doesn't depend on it). Branches on such values are recorded with their
/// expression in the symbolic trace, so the engine can solve the path condition with one branch negated.
/// </summary>
/// <remarks>
/// Slots are addressed relative to the frame of the current method: the arguments, then the locals, then the
/// evaluation stack (the instrumenter knows the depth of the stack at each instruction). The hooks that replace an
/// IL instruction compute its concrete result with the same semantics (including exceptions).
/// Recording only happens on the thread that called <see cref="BeginExecution"/>; elsewhere the hooks only compute the
/// concrete values.
/// </remarks>
public static unsafe class Symbolic
{
    private const int MaxFrames = 1_000_000;
    private const int MaxTrackedStrings = 64;

    // int.Parse: at most 9 digits, so the number doesn't overflow
    private const int MaxParsedDigits = 9;

    private static readonly SymbolicTraceHeader* DummyTrace = CreateDummyTrace();
    private static SymbolicTraceHeader* s_trace = DummyTrace;

    [ThreadStatic]
    private static State? t_state;

    /// <summary>The region the expressions and branches are written to.</summary>
    public static SymbolicTraceHeader* Trace => s_trace;

    /// <summary><see langword="true"/> when the current thread records the symbolic trace.</summary>
    public static bool IsRecording => t_state is not null;

    /// <summary>Uses the given region (initialized with <see cref="SymbolicTraceHeader.Initialize"/>) for the trace.</summary>
    public static void Attach(SymbolicTraceHeader* trace) => s_trace = trace is null ? DummyTrace : trace;

    public static void Detach() => s_trace = DummyTrace;

    /// <summary>Clears the trace and starts recording on the current thread.</summary>
    /// <param name="readCount">Returns the number of reads done on the input so far, to find the read a <c>FuzzInput</c> method just did.</param>
    public static void BeginExecution(Func<int>? readCount = null)
    {
        SymbolicTraceHeader.Reset(s_trace);
        var state = new State { ReadCount = readCount };
        state.LastReadCount = readCount?.Invoke() ?? 0;
        t_state = state;
    }

    /// <summary>Stops recording on the current thread.</summary>
    public static void EndExecution() => t_state = null;

    /// <summary>A stable key for a method, used to match the arguments prepared by a caller with the method entered.</summary>
    public static int GetMethodKey(string name, int argumentCount)
    {
        ArgumentNullException.ThrowIfNull(name);
        var hash = 2166136261u;
        foreach (var c in name)
        {
            hash = (hash ^ c) * 16777619u;
        }

        hash = (hash ^ (uint)argumentCount) * 16777619u;
        return (int)(hash | 1); // Never 0: 0 means "no key"
    }

    /// <summary>Creates the expression of a value read from the input.</summary>
    /// <param name="readIndex">Index of the read in the read log.</param>
    /// <param name="width">Width of the value in bits.</param>
    /// <param name="signed">Whether the value is extended with its sign to <paramref name="stackWidth"/>.</param>
    /// <param name="stackWidth">Width of the value on the evaluation stack (32 or 64).</param>
    public static int CreateInputValue(int readIndex, int width, bool signed, int stackWidth)
    {
        if (t_state is null || readIndex < 0)
            return 0;

        var variable = NewNode(SymbolicOp.Variable, width, left: -1, right: 0, value: readIndex);
        return Resize(variable, stackWidth, signed);
    }

    /// <summary>Marks the bytes of an array as the bytes of a read of the input (<c>array[k]</c> is byte <c>k</c> of the read).</summary>
    public static void RegisterInputBytes(byte[] array, int readIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        var state = t_state;
        if (state is null || readIndex < 0)
            return;

        var shadow = new int[array.Length];
        Array.Fill(shadow, -(readIndex + 1)); // Variables created on first load
        state.Arrays[array] = shadow;
        state.InputArrays.Add((array, readIndex));
    }

    /// <summary>Marks the characters of a string as those of a string read from the input, like <see cref="InputString"/>.</summary>
    public static void RegisterInputString(string text, int readIndex)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (t_state is { } state && readIndex >= 0)
        {
            state.AddString(text, new StringShadow(readIndex, 0, text.Length));
        }
    }

    /// <summary>
    /// Marks <c>array[offset..offset + length]</c> as the bytes of the input (byte <c>k</c> of the input at
    /// <c>offset + k</c>): the spans the target reads from it (<c>ReadOnlySpan&lt;byte&gt;</c> parameter,
    /// <c>FuzzInput.ReadBytesAsSpan</c>) are symbolic. <paramref name="resolve"/> returns the read of an input offset, found
    /// when the byte is loaded (the reads are done during the execution): <c>(readIndex &lt;&lt; 32) | indexInRead</c>, or
    /// -1 when it is not a read of bytes.
    /// </summary>
    public static void RegisterInputMemory(byte[] array, int offset, int length, Func<int, long> resolve)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentNullException.ThrowIfNull(resolve);
        var state = t_state;
        if (state is null || length <= 0)
            return;

        state.InputMemory.Add(new InputMemory(array, offset, length, resolve));
    }

    /// <summary>Sets the expressions of the arguments of the next method entered with <paramref name="methodKey"/> (e.g. the fuzz target).</summary>
    public static void SetArguments(ReadOnlySpan<int> nodes, int methodKey)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Prepare(nodes, methodKey);
    }

    // ---- Frames ----

    /// <summary>Called at the start of an instrumented method. Returns the frame id to pass to <see cref="Restore"/>.</summary>
    public static int Enter(int argumentCount, int frameSize, int methodKey)
    {
        var state = t_state;
        if (state is null || state.FrameCount >= MaxFrames)
            return 0;

        var frameBase = state.FrameTop;
        var frameTop = frameBase + frameSize;
        state.EnsureSlots(frameTop);
        Array.Clear(state.Slots, frameBase, frameSize);

        if (state.PendingKey == methodKey && state.PendingDepth == state.FrameCount)
        {
            // Constructors: the caller (newobj) doesn't pass 'this'
            var shift = argumentCount - state.PendingCount;
            if (shift is 0 or 1)
            {
                state.PendingArguments.AsSpan(0, state.PendingCount).CopyTo(state.Slots.AsSpan(frameBase + shift));
            }
        }

        state.PendingKey = 0;
        state.PushFrame(frameBase, frameTop, methodKey);
        return state.FrameCount;
    }

    /// <summary>Called at the start of exception handlers: removes the frames of the methods the exception went through.</summary>
    public static void Restore(int frame)
    {
        var state = t_state;
        if (state is null || frame <= 0)
            return;

        while (state.FrameCount > frame)
        {
            state.PopFrame();
        }
    }

    /// <summary>Called before <c>ret</c> in a method returning an integer: the value to return is in <paramref name="slot"/>.</summary>
    public static void Return(int slot)
    {
        var state = t_state;
        if (state is null || state.FrameCount == 0)
            return;

        state.ReturnNode = state.Get(slot);
        state.ReturnKey = state.CurrentKey;
        state.ReturnDepth = state.FrameCount;
        state.PopFrame();
    }

    /// <summary>Called before <c>ret</c> in other methods.</summary>
    public static void Leave()
    {
        var state = t_state;
        if (state is null || state.FrameCount == 0)
            return;

        state.ReturnKey = 0;
        state.PopFrame();
    }

    /// <summary>Called before a call: the arguments are in the slots starting at <paramref name="firstSlot"/>.</summary>
    public static void PrepareCall(int firstSlot, int count, int methodKey)
    {
        var state = t_state;
        if (state is null)
            return;

        state.EnsurePending(count);
        for (var i = 0; i < count; i++)
        {
            state.PendingArguments[i] = state.Get(firstSlot + i);
        }

        state.PendingCount = count;
        state.PendingKey = methodKey;
        state.PendingDepth = state.FrameCount;
        state.ReturnKey = 0;
    }

    /// <summary>
    /// Called after a call: restores the frame of the caller (the callee may have thrown through a method that isn't
    /// instrumented) and stores the expression of the returned value in <paramref name="slot"/> (-1: no value).
    /// </summary>
    public static void AfterCall(int slot, int methodKey, int frame)
    {
        var state = t_state;
        if (state is null)
            return;

        Restore(frame);
        var node = state.ReturnKey == methodKey && state.ReturnDepth == state.FrameCount + 1 ? state.ReturnNode : 0;
        state.ReturnKey = 0;
        state.PendingKey = 0;
        if (slot >= 0)
        {
            state.Set(slot, node);
        }
    }

    /// <summary>Called after a call to a <c>FuzzInput</c> method returning an integer.</summary>
    public static void InputRead(int slot, int width, int signed, int stackWidth)
    {
        var state = t_state;
        if (state is null)
            return;

        var readIndex = state.TakeNewRead();
        state.Set(slot, readIndex < 0 ? 0 : CreateInputValue(readIndex, width, signed != 0, stackWidth));
    }

    /// <summary>Called after a call to a <c>FuzzInput</c> method returning a byte array, with the array.</summary>
    public static void InputBytes(object? array)
    {
        var state = t_state;
        if (state is null)
            return;

        var readIndex = state.TakeNewRead();
        if (readIndex >= 0 && array is byte[] bytes)
        {
            RegisterInputBytes(bytes, readIndex);
        }
    }

    /// <summary>Called after a call to a <c>FuzzInput</c> method returning a string, with the string.</summary>
    /// <remarks>
    /// The expression of character <c>k</c> is a variable for character <c>k</c> of the read, with its value: the engine decodes the bytes of the read to find
    /// the byte it comes from, and uses the value when it doesn't come from a single byte (multi-byte UTF-8 sequence, escape sequence...).
    /// </remarks>
    public static void InputString(object? value)
    {
        var state = t_state;
        if (state is null)
            return;

        var readIndex = state.TakeNewRead();
        if (readIndex >= 0 && value is string text)
        {
            state.AddString(text, new StringShadow(readIndex, 0, text.Length));
        }
    }

    /// <summary>Replaces <c>string.get_Chars</c>: returns <c>s[index]</c>, and its expression if the character comes from the input.</summary>
    public static int StringChar(string s, int index, int slot)
    {
        var value = s[index]; // Throws like the original call
        var state = t_state;
        if (state is null)
            return value;

        var node = 0;
        if (state.Strings.TryGetValue(s, out var shadow) && index < shadow.Tracked)
        {
            node = GetCharacterNode(shadow, index, value);
        }

        state.Set(slot, node);
        return value;
    }

    /// <summary>The expression of the character <paramref name="index"/> of a string of the input (created on first use).</summary>
    private static int GetCharacterNode(StringShadow shadow, int index, char value)
    {
        shadow.Nodes ??= new int[shadow.Tracked];
        var node = shadow.Nodes[index];
        if (node == 0)
        {
            node = Resize(NewNode(SymbolicOp.Variable, 16, left: shadow.Offset + index, right: value, value: shadow.ReadIndex), 32, signed: false);
            shadow.Nodes[index] = node;
        }

        return node;
    }

    /// <summary>
    /// Called after <c>int.Parse</c> with its result: when it is the value of a string of the input made of decimal digits
    /// (the most recent such string), the result is a <see cref="SymbolicOp.ParsedNumber"/> node. Then a condition on the
    /// parsed number is solved on the number, and the solution is written as text in place of its digits.
    /// </summary>
    public static void ParsedInt32(int value, int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, state.RecentStrings.Count == 0 ? 0 : CreateParsedNumber(state, value));
    }

    /// <summary><see cref="ParsedInt32"/> after <c>int.TryParse</c>: <paramref name="slot"/> is the slot of the local of the <c>out</c> argument.</summary>
    public static void TryParsedInt32(int success, int value, int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, success == 0 || state.RecentStrings.Count == 0 ? 0 : CreateParsedNumber(state, value));
    }

    private static int CreateParsedNumber(State state, int value)
    {
        for (var i = state.RecentStrings.Count - 1; i >= 0; i--)
        {
            var text = state.RecentStrings[i];
            var shadow = state.Strings[text];
            // The number is written back as text in a string read only
            if (shadow.IsBytes || text.Length is 0 or > MaxParsedDigits || shadow.Tracked < text.Length || !IsNumber(text, value))
                continue;

            return NewNode(SymbolicOp.ParsedNumber, 32, left: shadow.Offset, right: text.Length, value: shadow.ReadIndex);
        }

        return 0;

        static bool IsNumber(string text, int value)
        {
            var number = 0;
            foreach (var c in text)
            {
                if (!char.IsAsciiDigit(c))
                    return false;

                number = (number * 10) + (c - '0');
            }

            return number == value;
        }
    }

    /// <summary>
    /// Called after <c>Substring</c>, <c>Trim</c> or <c>Split</c> with its result: finds the part of a string of the input it comes from, so its characters stay symbolic.
    /// </summary>
    public static void DeriveString(object? result)
    {
        var state = t_state;
        if (state is null || (state.Strings.Count == 0 && state.InputMemory.Count == 0 && state.InputArrays.Count == 0))
            return;

        if (result is string text)
        {
            if (Derive(state, text, start: 0) < 0)
            {
                DeriveFromBytes(state, text);
            }
        }
        else if (result is string[] parts)
        {
            // The parts are in the order of the source: search each one after the previous one
            var start = 0;
            foreach (var part in parts)
            {
                if (part is not null)
                {
                    var end = Derive(state, part, start);
                    if (end >= 0)
                    {
                        start = end;
                    }
                }
            }
        }

        static int Derive(State state, string text, int start)
        {
            if (text.Length == 0 || state.Strings.ContainsKey(text))
                return -1;

            for (var i = state.RecentStrings.Count - 1; i >= 0; i--)
            {
                var source = state.RecentStrings[i];
                var shadow = state.Strings[source];
                if (start >= shadow.Tracked || ReferenceEquals(source, text))
                    continue;

                var index = source.IndexOf(text, Math.Min(start, source.Length), StringComparison.Ordinal);
                if (index < 0 || index >= shadow.Tracked)
                    continue;

                state.AddString(text, new StringShadow(shadow.ReadIndex, shadow.Offset + index, Math.Min(text.Length, shadow.Tracked - index)) { IsBytes = shadow.IsBytes });
                return index + text.Length;
            }

            return -1;
        }
    }

    /// <summary>
    /// Called after a call that creates a string (<c>StringBuilder.ToString</c>, <c>Encoding.GetString</c>,
    /// <c>new string(span)</c>...): a string of at least 2 characters found in a string of the input, or written in ASCII in
    /// the bytes of the input, keeps symbolic characters. The decoders of the targets (UTF-8 by hand, a
    /// <c>StringBuilder</c>) are not instrumented: the string is found by its content.
    /// </summary>
    public static void DeriveCreatedString(object? result)
    {
        if (result is string { Length: >= 2 } text && t_state is { } state && !state.Strings.ContainsKey(text))
        {
            DeriveString(text);
        }
    }

    // A string written in ASCII in the bytes of the input: its characters are the bytes (the longest ASCII prefix of the
    // string that matches, of at least 2 characters or the whole string)
    private static void DeriveFromBytes(State state, string text)
    {
        if (text.Length == 0 || text[0] >= 0x80)
            return;

        foreach (var memory in state.InputMemory)
        {
            var bytes = memory.Array.AsSpan(memory.Offset, memory.Length);
            if (FindAscii(bytes, text, out var index, out var length))
            {
                var read = memory.Resolve(index);
                if (read < 0)
                    continue;

                var readIndex = (int)(read >> 32);
                var indexInRead = (int)read;
                state.AddString(text, new StringShadow(readIndex, indexInRead, length) { IsBytes = true });
                return;
            }
        }

        foreach (var (array, readIndex) in state.InputArrays)
        {
            if (FindAscii(array, text, out var index, out var length))
            {
                state.AddString(text, new StringShadow(readIndex, index, length) { IsBytes = true });
                return;
            }
        }

        static bool FindAscii(ReadOnlySpan<byte> bytes, string text, out int index, out int length)
        {
            var start = 0;
            while (start < bytes.Length)
            {
                var found = bytes[start..].IndexOf((byte)text[0]);
                if (found < 0)
                    break;

                index = start + found;
                length = 0;
                while (length < text.Length && index + length < bytes.Length && text[length] < 0x80 && bytes[index + length] == text[length])
                {
                    length++;
                }

                if (length == text.Length || length >= 2)
                    return true;

                start = index + 1;
            }

            index = -1;
            length = 0;
            return false;
        }
    }

    /// <summary>
    /// Replaces <c>ldind.i1</c> to <c>ldind.u4</c> on a managed pointer: the value is symbolic when the pointer is into the
    /// bytes of the input (a span of the input), the characters of a string of the input (<c>span[i]</c> after
    /// <c>AsSpan</c>) or an array with symbolic elements. The address is in <paramref name="slot"/>, the value goes there.
    /// There is one hook per type of the pointer, so the instrumented code stays verifiable.
    /// </summary>
    public static int LoadIndirectBoolean(ref bool address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<bool, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectChar(ref char address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<char, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectSByte(ref sbyte address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<sbyte, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectByte(ref byte address, int slot, int instruction) => LoadIndirect(ref address, slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectInt16(ref short address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<short, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectUInt16(ref ushort address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<ushort, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectInt32(ref int address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<int, byte>(ref address), slot, instruction);

    /// <inheritdoc cref="LoadIndirectBoolean"/>
    public static int LoadIndirectUInt32(ref uint address, int slot, int instruction) => LoadIndirect(ref Unsafe.As<uint, byte>(ref address), slot, instruction);

    private static int LoadIndirect(ref byte address, int slot, int instruction)
    {
        var kind = (SymbolicInstruction)instruction;
        var size = kind switch
        {
            SymbolicInstruction.LdindI1 or SymbolicInstruction.LdindU1 => 1,
            SymbolicInstruction.LdindI2 or SymbolicInstruction.LdindU2 => 2,
            SymbolicInstruction.LdindI4 or SymbolicInstruction.LdindU4 => 4,
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        var value = kind switch
        {
            SymbolicInstruction.LdindI1 => (sbyte)address,
            SymbolicInstruction.LdindU1 => address,
            SymbolicInstruction.LdindI2 => Unsafe.ReadUnaligned<short>(ref address),
            SymbolicInstruction.LdindU2 => Unsafe.ReadUnaligned<ushort>(ref address),
            _ => Unsafe.ReadUnaligned<int>(ref address),
        };

        var state = t_state;
        if (state is null)
            return value;

        var node = FindIndirectNode(state, ref address, size, value);
        var signed = kind is SymbolicInstruction.LdindI1 or SymbolicInstruction.LdindI2 or SymbolicInstruction.LdindI4;
        state.Set(slot, node == 0 ? 0 : Resize(node, 32, signed));
        return value;
    }

    // ---- Integers read from bytes ----

    // Replace BinaryPrimitives.Read* and BitConverter.To*: they return the value, and its expression (the bytes of the
    // input put together) when at least one of the bytes is symbolic.

    public static short ReadInt16LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt16LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 2, signed: true, bigEndian: false);
        return value;
    }

    public static short ReadInt16BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt16BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 2, signed: true, bigEndian: true);
        return value;
    }

    public static ushort ReadUInt16LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt16LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 2, signed: false, bigEndian: false);
        return value;
    }

    public static ushort ReadUInt16BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt16BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 2, signed: false, bigEndian: true);
        return value;
    }

    public static int ReadInt32LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 4, signed: true, bigEndian: false);
        return value;
    }

    public static int ReadInt32BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt32BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 4, signed: true, bigEndian: true);
        return value;
    }

    public static uint ReadUInt32LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt32LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 4, signed: false, bigEndian: false);
        return value;
    }

    public static uint ReadUInt32BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 4, signed: false, bigEndian: true);
        return value;
    }

    public static long ReadInt64LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt64LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 8, signed: true, bigEndian: false);
        return value;
    }

    public static long ReadInt64BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadInt64BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 8, signed: true, bigEndian: true);
        return value;
    }

    public static ulong ReadUInt64LittleEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt64LittleEndian(source); // Throws like the original call
        RecordBytes(source, slot, 8, signed: false, bigEndian: false);
        return value;
    }

    public static ulong ReadUInt64BigEndian(ReadOnlySpan<byte> source, int slot)
    {
        var value = BinaryPrimitives.ReadUInt64BigEndian(source); // Throws like the original call
        RecordBytes(source, slot, 8, signed: false, bigEndian: true);
        return value;
    }

    public static short ToInt16(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToInt16(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 2, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static short ToInt16(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToInt16(value);
        RecordBytes(value, slot, 2, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static ushort ToUInt16(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToUInt16(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 2, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static ushort ToUInt16(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToUInt16(value);
        RecordBytes(value, slot, 2, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static int ToInt32(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToInt32(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 4, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static int ToInt32(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToInt32(value);
        RecordBytes(value, slot, 4, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static uint ToUInt32(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToUInt32(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 4, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static uint ToUInt32(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToUInt32(value);
        RecordBytes(value, slot, 4, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static long ToInt64(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToInt64(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 8, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static long ToInt64(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToInt64(value);
        RecordBytes(value, slot, 8, signed: true, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static ulong ToUInt64(byte[] value, int startIndex, int slot)
    {
        var result = BitConverter.ToUInt64(value, startIndex);
        RecordBytes(value.AsSpan(startIndex), slot, 8, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    public static ulong ToUInt64(ReadOnlySpan<byte> value, int slot)
    {
        var result = BitConverter.ToUInt64(value);
        RecordBytes(value, slot, 8, signed: false, bigEndian: !BitConverter.IsLittleEndian);
        return result;
    }

    private static void RecordBytes(ReadOnlySpan<byte> source, int slot, int size, bool signed, bool bigEndian)
    {
        var state = t_state;
        if (state is null)
            return;

        Span<int> bytes = stackalloc int[size];
        var isSymbolic = false;
        for (var i = 0; i < size; i++)
        {
            bytes[i] = FindIndirectNode(state, ref Unsafe.AsRef(in source[i]), 1, source[i]);
            isSymbolic |= bytes[i] != 0;
        }

        if (!isSymbolic)
        {
            state.Set(slot, 0);
            return;
        }

        // b0 | b1 << 8 | ...
        var width = size == 8 ? 64 : 32;
        var result = 0;
        ulong constant = 0;
        for (var i = 0; i < size; i++)
        {
            var shift = 8 * (bigEndian ? size - 1 - i : i);
            if (bytes[i] == 0)
            {
                constant |= (ulong)source[i] << shift;
                continue;
            }

            var node = Resize(Resize(bytes[i], 8, signed: false), width, signed: false);
            if (shift != 0)
            {
                node = NewNode(SymbolicOp.ShiftLeft, width, node, Constant(shift, width), 0);
            }

            result = result == 0 ? node : NewNode(SymbolicOp.Or, width, result, node, 0);
        }

        if (constant != 0)
        {
            result = NewNode(SymbolicOp.Or, width, result, Constant((long)constant, width), 0);
        }

        state.Set(slot, size == 2 && signed ? Resize(Resize(result, 16, signed: false), 32, signed: true) : result);
    }

    private static int FindIndirectNode(State state, ref byte address, int size, int value)
    {
        if (size == 1)
        {
            foreach (var memory in state.InputMemory)
            {
                var offset = Unsafe.ByteOffset(ref MemoryMarshal.GetArrayDataReference(memory.Array), ref address) - memory.Offset;
                if (offset < 0 || offset >= memory.Length)
                    continue;

                memory.Nodes ??= new int[memory.Length];
                var node = memory.Nodes[offset];
                if (node == 0)
                {
                    var read = memory.Resolve((int)offset);
                    if (read < 0)
                        return 0;

                    node = NewNode(SymbolicOp.Variable, 8, left: (int)read, right: 0, value: (int)(read >> 32));
                    memory.Nodes[offset] = node;
                }

                return node;
            }
        }

        if (size == 2)
        {
            foreach (var text in state.RecentStrings)
            {
                var offset = Unsafe.ByteOffset(ref Unsafe.As<char, byte>(ref Unsafe.AsRef(in text.GetPinnableReference())), ref address);
                if (offset < 0 || offset >= text.Length * 2L || (offset & 1) != 0)
                    continue;

                var shadow = state.Strings[text];
                var index = (int)(offset / 2);
                return index < shadow.Tracked ? GetCharacterNode(shadow, index, (char)value) : 0;
            }
        }

        foreach (var (array, shadow) in state.Arrays)
        {
            if (array is not Array instance || instance.Length == 0)
                continue;

            var elementSize = (int)(Buffer.ByteLength(instance) / instance.Length);
            var offset = Unsafe.ByteOffset(ref MemoryMarshal.GetArrayDataReference(instance), ref address);
            if (offset < 0 || offset >= (long)elementSize * instance.Length)
                continue;

            if (elementSize != size || offset % elementSize != 0)
                return 0;

            var index = (int)(offset / elementSize);
            var node = shadow[index];
            if (node < 0)
            {
                node = NewNode(SymbolicOp.Variable, 8, left: index, right: 0, value: -node - 1);
                shadow[index] = node;
            }

            return node;
        }

        return 0;
    }

    /// <summary>
    /// Replaces a call to a <c>char</c> predicate (<c>char.IsAsciiDigit</c>, <c>char.IsLetter</c>...): returns its result, and
    /// the condition on the character when it comes from the input. The Unicode predicates are modeled on ASCII (the
    /// characters of the input are 7-bit variables).
    /// </summary>
    public static int CharPredicate(int c, int slot, int predicate)
    {
        var value = (char)c;
        var kind = (SymbolicCharPredicate)predicate;
        var result = kind switch
        {
            SymbolicCharPredicate.IsAsciiDigit => char.IsAsciiDigit(value),
            SymbolicCharPredicate.IsAsciiLetter => char.IsAsciiLetter(value),
            SymbolicCharPredicate.IsAsciiLetterLower => char.IsAsciiLetterLower(value),
            SymbolicCharPredicate.IsAsciiLetterUpper => char.IsAsciiLetterUpper(value),
            SymbolicCharPredicate.IsAsciiLetterOrDigit => char.IsAsciiLetterOrDigit(value),
            SymbolicCharPredicate.IsAsciiHexDigit => char.IsAsciiHexDigit(value),
            SymbolicCharPredicate.IsDigit => char.IsDigit(value),
            SymbolicCharPredicate.IsLetter => char.IsLetter(value),
            SymbolicCharPredicate.IsLetterOrDigit => char.IsLetterOrDigit(value),
            SymbolicCharPredicate.IsLower => char.IsLower(value),
            SymbolicCharPredicate.IsUpper => char.IsUpper(value),
            SymbolicCharPredicate.IsWhiteSpace => char.IsWhiteSpace(value),
            SymbolicCharPredicate.IsAsciiHexDigitLower => char.IsAsciiHexDigitLower(value),
            SymbolicCharPredicate.IsAsciiHexDigitUpper => char.IsAsciiHexDigitUpper(value),
            SymbolicCharPredicate.IsControl => char.IsControl(value),
            _ => throw new InvalidProgramException("Unexpected predicate " + predicate),
        };

        var state = t_state;
        if (state is null)
            return result ? 1 : 0;

        var argument = state.Get(slot);
        state.Set(slot, argument == 0 || value >= 0x80 ? 0 : CreateCharPredicate(Resize(argument, 32, signed: false), kind));
        return result ? 1 : 0;

        static int CreateCharPredicate(int x, SymbolicCharPredicate kind)
        {
            return kind switch
            {
                SymbolicCharPredicate.IsAsciiDigit or SymbolicCharPredicate.IsDigit => Digit(x),
                SymbolicCharPredicate.IsAsciiLetter or SymbolicCharPredicate.IsLetter => Letter(x),
                SymbolicCharPredicate.IsAsciiLetterLower or SymbolicCharPredicate.IsLower => Range(x, 'a', 'z'),
                SymbolicCharPredicate.IsAsciiLetterUpper or SymbolicCharPredicate.IsUpper => Range(x, 'A', 'Z'),
                SymbolicCharPredicate.IsAsciiLetterOrDigit or SymbolicCharPredicate.IsLetterOrDigit => Or(Digit(x), Letter(x)),
                SymbolicCharPredicate.IsAsciiHexDigit => Or(Digit(x), Range(NewNode(SymbolicOp.Or, 32, x, Constant(0x20, 32), 0), 'a', 'f')),
                SymbolicCharPredicate.IsAsciiHexDigitLower => Or(Digit(x), Range(x, 'a', 'f')),
                SymbolicCharPredicate.IsAsciiHexDigitUpper => Or(Digit(x), Range(x, 'A', 'F')),
                SymbolicCharPredicate.IsControl => Or(NewNode(SymbolicOp.Compare, 32, x, Constant(0x7F, 32), 0, SymbolicComparison.Equal), Range(x, '\0', (char)0x1F)),
                SymbolicCharPredicate.IsWhiteSpace => Or(NewNode(SymbolicOp.Compare, 32, x, Constant(' ', 32), 0, SymbolicComparison.Equal), Range(x, '\t', '\r')),
                _ => 0,
            };

            static int Digit(int x) => Range(x, '0', '9');

            // (c | 0x20) in 'a'..'z'
            static int Letter(int x) => Range(NewNode(SymbolicOp.Or, 32, x, Constant(0x20, 32), 0), 'a', 'z');

            // (uint)(x - min) <= max - min
            static int Range(int x, char min, char max)
                => NewNode(SymbolicOp.Compare, 32, NewNode(SymbolicOp.Sub, 32, x, Constant(min, 32), 0), Constant(max - min, 32), 0, SymbolicComparison.LessThanOrEqualUnsigned);

            static int Or(int a, int b) => NewNode(SymbolicOp.Or, 32, a, b, 0);
        }
    }

    /// <summary>
    /// Replaces <c>char.ToLowerInvariant</c>, <c>char.ToUpperInvariant</c>, <c>char.ToLower</c> and <c>char.ToUpper</c>: for
    /// an ASCII character, a branch on the case of the letter (as the code of the method), and the converted character.
    /// </summary>
    public static int CharCase(int c, int slot, int conversion, int site)
    {
        var value = (char)c;
        var result = conversion switch
        {
            0 => char.ToLowerInvariant(value),
            1 => char.ToUpperInvariant(value),
            2 => char.ToLower(value),
            3 => char.ToUpper(value),
            _ => throw new InvalidProgramException("Unexpected conversion " + conversion),
        };

        var state = t_state;
        if (state is null)
            return result;

        var argument = state.Get(slot);
        if (argument == 0)
            return result;

        var toLower = conversion is 0 or 2;
        var converts = toLower ? char.IsAsciiLetterUpper(value) : char.IsAsciiLetterLower(value);
        if (value >= 0x80 || result != (converts ? value ^ 0x20 : value))
        {
            // Not ASCII, or a culture with other rules
            state.Set(slot, 0);
            return result;
        }

        var x = Resize(argument, 32, signed: false);
        var first = NewNode(SymbolicOp.Sub, 32, x, Constant(toLower ? 'A' : 'a', 32), 0);
        AddBranch(site, NewNode(SymbolicOp.Compare, 32, first, Constant(25, 32), 0, SymbolicComparison.LessThanOrEqualUnsigned), converts ? 1 : 0, 0, SymbolicBranchKind.Condition);
        state.Set(slot, converts ? NewNode(SymbolicOp.Xor, 32, x, Constant(0x20, 32), 0) : x);
        return result;
    }

    // ---- Math: a branch, as in the code of the method, and the operand it returns ----

    /// <summary>Replaces <c>Math.Min</c> and <c>Math.Max</c>.</summary>
    public static int Math32(int a, int b, int slot, int function, int site)
    {
        var first = IsFirst((SymbolicMathFunction)function, a, b, 32, out var comparison);
        RecordSelection(slot, comparison, a, b, 32, site, first);
        return first ? a : b;
    }

    public static long Math64(long a, long b, int slot, int function, int site)
    {
        var first = IsFirst((SymbolicMathFunction)function, a, b, 64, out var comparison);
        RecordSelection(slot, comparison, a, b, 64, site, first);
        return first ? a : b;
    }

    /// <summary>Replaces <c>Math.Abs</c>.</summary>
    public static int Abs32(int a, int slot, int site)
    {
        var result = Math.Abs(a);
        RecordAbs(slot, a, 32, site);
        return result;
    }

    public static long Abs64(long a, int slot, int site)
    {
        var result = Math.Abs(a);
        RecordAbs(slot, a, 64, site);
        return result;
    }

    /// <summary>Replaces <c>Math.Clamp</c>.</summary>
    public static int Clamp32(int value, int min, int max, int slot, int unsigned, int site)
    {
        var result = unsigned != 0 ? (int)Math.Clamp((uint)value, (uint)min, (uint)max) : Math.Clamp(value, min, max);
        RecordClamp(slot, value, min, max, 32, unsigned != 0, site);
        return result;
    }

    public static long Clamp64(long value, long min, long max, int slot, int unsigned, int site)
    {
        var result = unsigned != 0 ? (long)Math.Clamp((ulong)value, (ulong)min, (ulong)max) : Math.Clamp(value, min, max);
        RecordClamp(slot, value, min, max, 64, unsigned != 0, site);
        return result;
    }

    /// <summary>Whether the method returns its first operand: the result of <c>a comparison b</c>.</summary>
    private static bool IsFirst(SymbolicMathFunction function, long a, long b, int width, out SymbolicComparison comparison)
    {
        comparison = function switch
        {
            SymbolicMathFunction.Min => SymbolicComparison.LessThanOrEqual,
            SymbolicMathFunction.Max => SymbolicComparison.GreaterThanOrEqual,
            SymbolicMathFunction.MinUnsigned => SymbolicComparison.LessThanOrEqualUnsigned,
            SymbolicMathFunction.MaxUnsigned => SymbolicComparison.GreaterThanOrEqualUnsigned,
            _ => throw new InvalidProgramException("Unexpected function " + function),
        };
        return Evaluate(comparison, a, b, width);
    }

    private static void RecordSelection(int slot, SymbolicComparison comparison, long a, long b, int width, int site, bool first)
    {
        var state = t_state;
        if (state is null)
            return;

        var result = state.Get(first ? slot : slot + 1);
        RecordCompareBranch(slot, comparison, a, b, width, site, first);
        state.Set(slot, result);
    }

    private static void RecordAbs(int slot, long a, int width, int site)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = state.Get(slot);
        if (node == 0)
            return;

        AddBranch(site, NewNode(SymbolicOp.Compare, 32, node, Constant(0, width), 0, SymbolicComparison.LessThan), a < 0 ? 1 : 0, 0, SymbolicBranchKind.Condition);
        if (a < 0)
        {
            state.Set(slot, NewNode(SymbolicOp.Neg, width, node, 0, 0));
        }
    }

    private static void RecordClamp(int slot, long value, long min, long max, int width, bool unsigned, int site)
    {
        var state = t_state;
        if (state is null)
            return;

        // value < min ? min : value > max ? max : value
        var maxNode = state.Get(slot + 2);
        var comparison = unsigned ? SymbolicComparison.LessThanUnsigned : SymbolicComparison.LessThan;
        var isLess = Evaluate(comparison, value, min, width);
        var node = state.Get(slot);
        var minNode = state.Get(slot + 1);
        RecordCompareBranch(slot, comparison, value, min, width, site, isLess);
        if (isLess)
        {
            state.Set(slot, minNode);
            return;
        }

        state.Set(slot + 1, maxNode);
        comparison = unsigned ? SymbolicComparison.GreaterThanUnsigned : SymbolicComparison.GreaterThan;
        var isGreater = Evaluate(comparison, value, max, width);
        RecordCompareBranch(slot, comparison, value, max, width, site, isGreater);
        state.Set(slot, isGreater ? maxNode : node);
    }

    // ---- Data movement ----

    public static void Copy(int from, int to)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(to, state.Get(from));
    }

    public static void Clear(int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, 0);
    }

    /// <summary>Called before <c>ldfld</c> (after <c>dup</c> of the instance): the loaded value goes to <paramref name="slot"/>.</summary>
    public static void LoadField(object? instance, int fieldKey, int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, instance is not null && state.Fields.TryGetValue(new FieldKey(instance, fieldKey), out var node) ? node : 0);
    }

    /// <summary>Called before <c>stfld</c> with the instance: the stored value is in <paramref name="slot"/>.</summary>
    public static void StoreField(object? instance, int fieldKey, int slot)
    {
        var state = t_state;
        if (state is null || instance is null)
            return;

        SetField(state, new FieldKey(instance, fieldKey), state.Get(slot));
    }

    /// <summary>Called after <c>ldsfld</c>.</summary>
    public static void LoadStaticField(int fieldKey, int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, state.Fields.TryGetValue(new FieldKey(null, fieldKey), out var node) ? node : 0);
    }

    /// <summary>Called before <c>stsfld</c>: the stored value is in <paramref name="slot"/>.</summary>
    public static void StoreStaticField(int fieldKey, int slot)
    {
        var state = t_state;
        if (state is null)
            return;

        SetField(state, new FieldKey(null, fieldKey), state.Get(slot));
    }

    // ---- Arithmetic ----

    public static int Binary32(int a, int b, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Add => a + b,
            SymbolicInstruction.AddOvf => checked(a + b),
            SymbolicInstruction.AddOvfUn => (int)checked(unchecked((uint)a) + unchecked((uint)b)),
            SymbolicInstruction.Sub => a - b,
            SymbolicInstruction.SubOvf => checked(a - b),
            SymbolicInstruction.SubOvfUn => (int)checked(unchecked((uint)a) - unchecked((uint)b)),
            SymbolicInstruction.Mul => a * b,
            SymbolicInstruction.MulOvf => checked(a * b),
            SymbolicInstruction.MulOvfUn => (int)checked(unchecked((uint)a) * unchecked((uint)b)),
            SymbolicInstruction.Div => a / b,
            SymbolicInstruction.DivUn => (int)((uint)a / (uint)b),
            SymbolicInstruction.Rem => a % b,
            SymbolicInstruction.RemUn => (int)((uint)a % (uint)b),
            SymbolicInstruction.And => a & b,
            SymbolicInstruction.Or => a | b,
            SymbolicInstruction.Xor => a ^ b,
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordBinary(slot, instruction, a, b, 32);
        return result;
    }

    public static long Binary64(long a, long b, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Add => a + b,
            SymbolicInstruction.AddOvf => checked(a + b),
            SymbolicInstruction.AddOvfUn => (long)checked(unchecked((ulong)a) + unchecked((ulong)b)),
            SymbolicInstruction.Sub => a - b,
            SymbolicInstruction.SubOvf => checked(a - b),
            SymbolicInstruction.SubOvfUn => (long)checked(unchecked((ulong)a) - unchecked((ulong)b)),
            SymbolicInstruction.Mul => a * b,
            SymbolicInstruction.MulOvf => checked(a * b),
            SymbolicInstruction.MulOvfUn => (long)checked(unchecked((ulong)a) * unchecked((ulong)b)),
            SymbolicInstruction.Div => a / b,
            SymbolicInstruction.DivUn => (long)((ulong)a / (ulong)b),
            SymbolicInstruction.Rem => a % b,
            SymbolicInstruction.RemUn => (long)((ulong)a % (ulong)b),
            SymbolicInstruction.And => a & b,
            SymbolicInstruction.Or => a | b,
            SymbolicInstruction.Xor => a ^ b,
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordBinary(slot, instruction, a, b, 64);
        return result;
    }

    public static int Shift32(int a, int amount, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Shl => a << amount,
            SymbolicInstruction.Shr => a >> amount,
            SymbolicInstruction.ShrUn => (int)((uint)a >> amount),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordShift(slot, instruction, a, amount, 32);
        return result;
    }

    public static long Shift64(long a, int amount, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Shl => a << amount,
            SymbolicInstruction.Shr => a >> amount,
            SymbolicInstruction.ShrUn => (long)((ulong)a >> amount),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordShift(slot, instruction, a, amount, 64);
        return result;
    }

    public static int Unary32(int a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction == SymbolicInstruction.Neg ? -a : ~a;
        RecordUnary(slot, instruction);
        return result;
    }

    public static long Unary64(long a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction == SymbolicInstruction.Neg ? -a : ~a;
        RecordUnary(slot, instruction);
        return result;
    }

    // ---- Comparisons and branches ----

    /// <summary>Replaces <c>ceq</c>, <c>cgt</c>, <c>clt</c> (and <c>.un</c>).</summary>
    public static int Compare32(int a, int b, int slot, int instruction)
    {
        var comparison = GetComparison(instruction);
        var result = Evaluate(comparison, a, b, 32) ? 1 : 0;
        RecordCompare(slot, comparison, a, b, 32);
        return result;
    }

    public static int Compare64(long a, long b, int slot, int instruction)
    {
        var comparison = GetComparison(instruction);
        var result = Evaluate(comparison, a, b, 64) ? 1 : 0;
        RecordCompare(slot, comparison, a, b, 64);
        return result;
    }

    /// <summary>Replaces a two-operand conditional branch: returns 1 if the branch is taken.</summary>
    public static int CompareBranch32(int a, int b, int slot, int instruction, int site)
    {
        var comparison = GetComparison(instruction);
        var taken = Evaluate(comparison, a, b, 32);
        RecordCompareBranch(slot, comparison, a, b, 32, site, taken);
        return taken ? 1 : 0;
    }

    public static int CompareBranch64(long a, long b, int slot, int instruction, int site)
    {
        var comparison = GetComparison(instruction);
        var taken = Evaluate(comparison, a, b, 64);
        RecordCompareBranch(slot, comparison, a, b, 64, site, taken);
        return taken ? 1 : 0;
    }

    /// <summary>Called before <c>brtrue</c>/<c>brfalse</c> with the value tested.</summary>
    public static void Branch32(int value, int slot, int site) => RecordBranch(slot, site, value != 0);

    public static void Branch64(long value, int slot, int site) => RecordBranch(slot, site, value != 0);

    /// <summary>Called before <c>switch</c> with the value tested.</summary>
    public static void Switch32(int value, int slot, int site, int caseCount)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = state.Get(slot);
        if (node != 0)
        {
            AddBranch(site, node, (uint)value < (uint)caseCount ? value : -1, caseCount, SymbolicBranchKind.Switch);
        }
    }

    // ---- Conversions ----

    public static int Conv32To32(int a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.ConvI1 => (sbyte)a,
            SymbolicInstruction.ConvU1 => (byte)a,
            SymbolicInstruction.ConvI2 => (short)a,
            SymbolicInstruction.ConvU2 => (ushort)a,
            SymbolicInstruction.ConvI4 or SymbolicInstruction.ConvU4 or SymbolicInstruction.ConvOvfI4 => a,
            SymbolicInstruction.ConvOvfI1 => checked((sbyte)a),
            SymbolicInstruction.ConvOvfU1 => checked((byte)a),
            SymbolicInstruction.ConvOvfI2 => checked((short)a),
            SymbolicInstruction.ConvOvfU2 => checked((ushort)a),
            SymbolicInstruction.ConvOvfU4 => (int)checked((uint)a),
            SymbolicInstruction.ConvOvfI1Un => checked((sbyte)(uint)a),
            SymbolicInstruction.ConvOvfU1Un => checked((byte)(uint)a),
            SymbolicInstruction.ConvOvfI2Un => checked((short)(uint)a),
            SymbolicInstruction.ConvOvfU2Un => checked((ushort)(uint)a),
            SymbolicInstruction.ConvOvfI4Un => checked((int)(uint)a),
            SymbolicInstruction.ConvOvfU4Un => a,
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordConversion(slot, instruction, 32);
        return result;
    }

    public static long Conv32To64(int a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvOvfI8 => a,
            SymbolicInstruction.ConvU8 or SymbolicInstruction.ConvOvfI8Un or SymbolicInstruction.ConvOvfU8Un => (long)(uint)a,
            SymbolicInstruction.ConvOvfU8 => (long)checked((ulong)a),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordConversion(slot, instruction, 32);
        return result;
    }

    public static int Conv64To32(long a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.ConvI1 => (sbyte)a,
            SymbolicInstruction.ConvU1 => (byte)a,
            SymbolicInstruction.ConvI2 => (short)a,
            SymbolicInstruction.ConvU2 => (ushort)a,
            SymbolicInstruction.ConvI4 or SymbolicInstruction.ConvU4 => (int)a,
            SymbolicInstruction.ConvOvfI1 => checked((sbyte)a),
            SymbolicInstruction.ConvOvfU1 => checked((byte)a),
            SymbolicInstruction.ConvOvfI2 => checked((short)a),
            SymbolicInstruction.ConvOvfU2 => checked((ushort)a),
            SymbolicInstruction.ConvOvfI4 => checked((int)a),
            SymbolicInstruction.ConvOvfU4 => (int)checked((uint)a),
            SymbolicInstruction.ConvOvfI1Un => checked((sbyte)(ulong)a),
            SymbolicInstruction.ConvOvfU1Un => checked((byte)(ulong)a),
            SymbolicInstruction.ConvOvfI2Un => checked((short)(ulong)a),
            SymbolicInstruction.ConvOvfU2Un => checked((ushort)(ulong)a),
            SymbolicInstruction.ConvOvfI4Un => checked((int)(ulong)a),
            SymbolicInstruction.ConvOvfU4Un => (int)checked((uint)(ulong)a),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordConversion(slot, instruction, 64);
        return result;
    }

    public static long Conv64To64(long a, int slot, int instruction)
    {
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvU8 or SymbolicInstruction.ConvOvfI8 or SymbolicInstruction.ConvOvfU8Un => a,
            SymbolicInstruction.ConvOvfU8 => (long)checked((ulong)a),
            SymbolicInstruction.ConvOvfI8Un => checked((long)(ulong)a),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordConversion(slot, instruction, 64);
        return result;
    }

    // ---- Arrays ----

    /// <summary>Replaces <c>ldelem.i1</c> to <c>ldelem.u4</c>: the array is in <paramref name="slot"/>, the element goes there.</summary>
    public static int LoadElement32(object? array, int index, int slot, int instruction)
    {
        ref var element = ref GetElement(array, index, GetElementSize(instruction));
        var result = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.LdelemI1 => (sbyte)element,
            SymbolicInstruction.LdelemU1 => element,
            SymbolicInstruction.LdelemI2 => Unsafe.ReadUnaligned<short>(ref element),
            SymbolicInstruction.LdelemU2 => Unsafe.ReadUnaligned<ushort>(ref element),
            SymbolicInstruction.LdelemI4 or SymbolicInstruction.LdelemU4 => Unsafe.ReadUnaligned<int>(ref element),
            _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
        };

        RecordLoadElement(array!, index, slot, instruction, 32);
        return result;
    }

    /// <summary>Replaces <c>ldelem.i8</c>.</summary>
    public static long LoadElement64(object? array, int index, int slot, int instruction)
    {
        ref var element = ref GetElement(array, index, 8);
        var result = Unsafe.ReadUnaligned<long>(ref element);
        RecordLoadElement(array!, index, slot, instruction, 64);
        return result;
    }

    /// <summary>Replaces <c>stelem.i1</c> to <c>stelem.i4</c>: the stored value is in <paramref name="slot"/>.</summary>
    public static void StoreElement32(object? array, int index, int value, int slot, int instruction)
    {
        var size = GetElementSize(instruction);
        ref var element = ref GetElement(array, index, size);
        switch (size)
        {
            case 1:
                element = (byte)value;
                break;
            case 2:
                Unsafe.WriteUnaligned(ref element, (short)value);
                break;
            default:
                Unsafe.WriteUnaligned(ref element, value);
                break;
        }

        RecordStoreElement(array!, index, slot, size * 8);
    }

    /// <summary>Replaces <c>stelem.i8</c>.</summary>
    public static void StoreElement64(object? array, int index, long value, int slot, int instruction)
    {
        ref var element = ref GetElement(array, index, 8);
        Unsafe.WriteUnaligned(ref element, value);
        RecordStoreElement(array!, index, slot, 64);
    }

    // ---- Recording ----

    private static void RecordBinary(int slot, int instruction, long a, long b, int width)
    {
        var state = t_state;
        if (state is null)
            return;

        var left = state.Get(slot);
        var right = state.Get(slot + 1);
        if (left == 0 && right == 0)
        {
            state.Set(slot, 0);
            return;
        }

        var op = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Add or SymbolicInstruction.AddOvf or SymbolicInstruction.AddOvfUn => SymbolicOp.Add,
            SymbolicInstruction.Sub or SymbolicInstruction.SubOvf or SymbolicInstruction.SubOvfUn => SymbolicOp.Sub,
            SymbolicInstruction.Mul or SymbolicInstruction.MulOvf or SymbolicInstruction.MulOvfUn => SymbolicOp.Mul,
            SymbolicInstruction.Div => SymbolicOp.DivSigned,
            SymbolicInstruction.DivUn => SymbolicOp.DivUnsigned,
            SymbolicInstruction.Rem => SymbolicOp.RemSigned,
            SymbolicInstruction.RemUn => SymbolicOp.RemUnsigned,
            SymbolicInstruction.And => SymbolicOp.And,
            SymbolicInstruction.Or => SymbolicOp.Or,
            _ => SymbolicOp.Xor,
        };

        state.Set(slot, MakeBinary(op, width, left != 0 ? left : Constant(a, width), right != 0 ? right : Constant(b, width), a, b, left == 0, right == 0));
    }

    private static void RecordShift(int slot, int instruction, long a, int amount, int width)
    {
        var state = t_state;
        if (state is null)
            return;

        var left = state.Get(slot);
        var right = state.Get(slot + 1);
        if (left == 0 && right == 0)
        {
            state.Set(slot, 0);
            return;
        }

        var op = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.Shl => SymbolicOp.ShiftLeft,
            SymbolicInstruction.Shr => SymbolicOp.ShiftRightSigned,
            _ => SymbolicOp.ShiftRightUnsigned,
        };

        // The amount is an int32: same width as the value for the expression
        var amountNode = right != 0 ? Resize(right, width, signed: false) : Constant(amount, width);
        state.Set(slot, MakeBinary(op, width, left != 0 ? left : Constant(a, width), amountNode, a, amount, left == 0, right == 0));
    }

    private static void RecordUnary(int slot, int instruction)
    {
        var state = t_state;
        if (state is null)
            return;

        var operand = state.Get(slot);
        if (operand != 0)
        {
            state.Set(slot, NewNode((SymbolicInstruction)instruction == SymbolicInstruction.Neg ? SymbolicOp.Neg : SymbolicOp.Not, NodeWidth(operand), operand, 0, 0));
        }
    }

    private static void RecordCompare(int slot, SymbolicComparison comparison, long a, long b, int width)
    {
        var state = t_state;
        if (state is null)
            return;

        state.Set(slot, MakeCompare(state, slot, comparison, a, b, width));
    }

    private static void RecordCompareBranch(int slot, SymbolicComparison comparison, long a, long b, int width, int site, bool taken)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = MakeCompare(state, slot, comparison, a, b, width);
        if (node != 0)
        {
            AddBranch(site, node, taken ? 1 : 0, 0, SymbolicBranchKind.Condition);
        }
    }

    private static void RecordBranch(int slot, int site, bool outcome)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = state.Get(slot);
        if (node != 0)
        {
            AddBranch(site, node, outcome ? 1 : 0, 0, SymbolicBranchKind.Condition);
        }
    }

    private static int MakeCompare(State state, int slot, SymbolicComparison comparison, long a, long b, int width)
    {
        var left = state.Get(slot);
        var right = state.Get(slot + 1);
        if (left == 0 && right == 0)
            return 0;

        // (x == y) == 0 is !(x == y), (x == y) != 0 is x == y: keep conditions as comparisons
        if (right == 0 && b == 0 && comparison is SymbolicComparison.Equal or SymbolicComparison.NotEqual && IsCompare(left))
            return comparison == SymbolicComparison.NotEqual ? left : Negate(left);

        return NewNode(SymbolicOp.Compare, 32, left != 0 ? left : Constant(a, width), right != 0 ? right : Constant(b, width), 0, comparison);
    }

    private static void RecordConversion(int slot, int instruction, int sourceWidth)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = state.Get(slot);
        if (node == 0)
            return;

        var (width, signed, stackWidth) = (SymbolicInstruction)instruction switch
        {
            SymbolicInstruction.ConvI1 or SymbolicInstruction.ConvOvfI1 or SymbolicInstruction.ConvOvfI1Un => (8, true, 32),
            SymbolicInstruction.ConvU1 or SymbolicInstruction.ConvOvfU1 or SymbolicInstruction.ConvOvfU1Un => (8, false, 32),
            SymbolicInstruction.ConvI2 or SymbolicInstruction.ConvOvfI2 or SymbolicInstruction.ConvOvfI2Un => (16, true, 32),
            SymbolicInstruction.ConvU2 or SymbolicInstruction.ConvOvfU2 or SymbolicInstruction.ConvOvfU2Un => (16, false, 32),
            SymbolicInstruction.ConvI4 or SymbolicInstruction.ConvU4 or SymbolicInstruction.ConvOvfI4 or SymbolicInstruction.ConvOvfU4
                or SymbolicInstruction.ConvOvfI4Un or SymbolicInstruction.ConvOvfU4Un => (32, false, 32),

            // From int32, conv.i8 sign-extends and conv.u8 zero-extends
            SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvOvfI8 or SymbolicInstruction.ConvOvfU8 => (sourceWidth, true, 64),
            _ => (sourceWidth, false, 64),
        };

        var truncated = Resize(node, Math.Min(width, sourceWidth), signed: false);
        state.Set(slot, Resize(truncated, stackWidth, signed));
    }

    private static void RecordLoadElement(object array, int index, int slot, int instruction, int stackWidth)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = 0;
        if (state.Arrays.TryGetValue(array, out var shadow) && (uint)index < (uint)shadow.Length)
        {
            node = shadow[index];
            if (node < 0)
            {
                // A byte of the input, not used yet
                node = NewNode(SymbolicOp.Variable, 8, left: index, right: 0, value: -node - 1);
                shadow[index] = node;
            }
        }

        var signed = (SymbolicInstruction)instruction is SymbolicInstruction.LdelemI1 or SymbolicInstruction.LdelemI2 or SymbolicInstruction.LdelemI4 or SymbolicInstruction.LdelemI8;
        state.Set(slot, node == 0 ? 0 : Resize(node, stackWidth, signed));
    }

    private static void RecordStoreElement(object array, int index, int slot, int elementWidth)
    {
        var state = t_state;
        if (state is null)
            return;

        var node = state.Get(slot);
        if (!state.Arrays.TryGetValue(array, out var shadow))
        {
            if (node == 0)
                return;

            shadow = new int[((Array)array).Length];
            state.Arrays[array] = shadow;
        }

        if ((uint)index < (uint)shadow.Length)
        {
            shadow[index] = node == 0 ? 0 : Resize(node, elementWidth, signed: false);
        }
    }

    private static void SetField(State state, FieldKey key, int node)
    {
        if (node == 0)
        {
            state.Fields.Remove(key);
        }
        else
        {
            state.Fields[key] = node;
        }
    }

    private static void AddBranch(int site, int node, int outcome, int caseCount, SymbolicBranchKind kind)
    {
        var trace = s_trace;
        if (trace->BranchCount >= trace->BranchCapacity)
        {
            trace->Overflow = 1;
            return;
        }

        ref var branch = ref SymbolicTraceHeader.Branches(trace)[trace->BranchCount];
        branch = default;
        branch.Site = site;
        branch.Node = node;
        branch.Outcome = outcome;
        branch.CaseCount = caseCount;
        branch.Kind = kind;
        trace->BranchCount++;
    }

    // ---- Nodes ----

    private static int MakeBinary(SymbolicOp op, int width, int left, int right, long a, long b, bool leftIsConstant, bool rightIsConstant)
    {
        var mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;

        // Identities, so expressions stay small
        if (rightIsConstant)
        {
            var value = (ulong)b & mask;
            switch (op)
            {
                case SymbolicOp.Add or SymbolicOp.Sub or SymbolicOp.Or or SymbolicOp.Xor or SymbolicOp.ShiftLeft or SymbolicOp.ShiftRightSigned or SymbolicOp.ShiftRightUnsigned when value == 0:
                case SymbolicOp.Mul or SymbolicOp.DivSigned or SymbolicOp.DivUnsigned when value == 1:
                case SymbolicOp.And when value == mask:
                    return left;
            }
        }

        if (leftIsConstant)
        {
            var value = (ulong)a & mask;
            switch (op)
            {
                case SymbolicOp.Add or SymbolicOp.Or or SymbolicOp.Xor when value == 0:
                case SymbolicOp.Mul when value == 1:
                case SymbolicOp.And when value == mask:
                    return right;
            }
        }

        return NewNode(op, width, left, right, 0);
    }

    private static int Constant(long value, int width) => NewNode(SymbolicOp.Constant, width, 0, 0, width == 64 ? value : (long)((ulong)value & ((1UL << width) - 1)));

    /// <summary>Truncates or extends a node to <paramref name="width"/> bits.</summary>
    private static int Resize(int node, int width, bool signed)
    {
        if (node == 0)
            return 0;

        var current = NodeWidth(node);
        if (current == width)
            return node;

        ref var n = ref Node(node);
        if (width < current)
        {
            // Truncating an extension back to the original width gives the original
            if (n.Op is SymbolicOp.ZeroExtend or SymbolicOp.SignExtend or SymbolicOp.Truncate && NodeWidth(n.Left) == width)
                return n.Left;

            return NewNode(SymbolicOp.Truncate, width, node, 0, 0);
        }

        return NewNode(signed ? SymbolicOp.SignExtend : SymbolicOp.ZeroExtend, width, node, 0, 0);
    }

    private static bool IsCompare(int node) => node > 0 && Node(node).Op == SymbolicOp.Compare;

    private static int Negate(int compare)
    {
        ref var n = ref Node(compare);
        var negated = n.Comparison switch
        {
            SymbolicComparison.Equal => SymbolicComparison.NotEqual,
            SymbolicComparison.NotEqual => SymbolicComparison.Equal,
            SymbolicComparison.LessThan => SymbolicComparison.GreaterThanOrEqual,
            SymbolicComparison.LessThanOrEqual => SymbolicComparison.GreaterThan,
            SymbolicComparison.GreaterThan => SymbolicComparison.LessThanOrEqual,
            SymbolicComparison.GreaterThanOrEqual => SymbolicComparison.LessThan,
            SymbolicComparison.LessThanUnsigned => SymbolicComparison.GreaterThanOrEqualUnsigned,
            SymbolicComparison.LessThanOrEqualUnsigned => SymbolicComparison.GreaterThanUnsigned,
            SymbolicComparison.GreaterThanUnsigned => SymbolicComparison.LessThanOrEqualUnsigned,
            _ => SymbolicComparison.LessThanUnsigned,
        };

        return NewNode(SymbolicOp.Compare, 32, n.Left, n.Right, 0, negated);
    }

    private static int NodeWidth(int node) => node > 0 && node < s_trace->NodeCount ? Node(node).Width : 0;

    private static ref SymbolicNode Node(int node) => ref SymbolicTraceHeader.Nodes(s_trace)[node];

    private static int NewNode(SymbolicOp op, int width, int left, int right, long value, SymbolicComparison comparison = default)
    {
        var trace = s_trace;
        var index = trace->NodeCount;
        if (index >= trace->NodeCapacity)
        {
            trace->Overflow = 1;
            return 0;
        }

        ref var node = ref SymbolicTraceHeader.Nodes(trace)[index];
        node = default;
        node.Op = op;
        node.Width = (byte)width;
        node.Comparison = comparison;
        node.Left = left;
        node.Right = right;
        node.Value = value;
        trace->NodeCount = index + 1;
        return index;
    }

    // ---- Helpers ----

    private static SymbolicComparison GetComparison(int instruction) => (SymbolicInstruction)instruction switch
    {
        SymbolicInstruction.Ceq or SymbolicInstruction.Beq => SymbolicComparison.Equal,
        SymbolicInstruction.BneUn => SymbolicComparison.NotEqual,
        SymbolicInstruction.Cgt or SymbolicInstruction.Bgt => SymbolicComparison.GreaterThan,
        SymbolicInstruction.CgtUn or SymbolicInstruction.BgtUn => SymbolicComparison.GreaterThanUnsigned,
        SymbolicInstruction.Clt or SymbolicInstruction.Blt => SymbolicComparison.LessThan,
        SymbolicInstruction.CltUn or SymbolicInstruction.BltUn => SymbolicComparison.LessThanUnsigned,
        SymbolicInstruction.Ble => SymbolicComparison.LessThanOrEqual,
        SymbolicInstruction.BleUn => SymbolicComparison.LessThanOrEqualUnsigned,
        SymbolicInstruction.Bge => SymbolicComparison.GreaterThanOrEqual,
        SymbolicInstruction.BgeUn => SymbolicComparison.GreaterThanOrEqualUnsigned,
        _ => throw new InvalidProgramException("Unexpected instruction " + instruction),
    };

    private static bool Evaluate(SymbolicComparison comparison, long a, long b, int width)
    {
        if (width == 32)
        {
            a = (int)a;
            b = (int)b;
        }

        var ua = width == 32 ? (uint)a : (ulong)a;
        var ub = width == 32 ? (uint)b : (ulong)b;
        return comparison switch
        {
            SymbolicComparison.Equal => a == b,
            SymbolicComparison.NotEqual => a != b,
            SymbolicComparison.LessThan => a < b,
            SymbolicComparison.LessThanOrEqual => a <= b,
            SymbolicComparison.GreaterThan => a > b,
            SymbolicComparison.GreaterThanOrEqual => a >= b,
            SymbolicComparison.LessThanUnsigned => ua < ub,
            SymbolicComparison.LessThanOrEqualUnsigned => ua <= ub,
            SymbolicComparison.GreaterThanUnsigned => ua > ub,
            _ => ua >= ub,
        };
    }

    private static int GetElementSize(int instruction) => (SymbolicInstruction)instruction switch
    {
        SymbolicInstruction.LdelemI1 or SymbolicInstruction.LdelemU1 or SymbolicInstruction.StelemI1 => 1,
        SymbolicInstruction.LdelemI2 or SymbolicInstruction.LdelemU2 or SymbolicInstruction.StelemI2 => 2,
        SymbolicInstruction.LdelemI8 or SymbolicInstruction.StelemI8 => 8,
        _ => 4,
    };

    private static ref byte GetElement(object? array, int index, int elementSize)
    {
        if (array is null)
            throw new NullReferenceException();

        var a = Unsafe.As<Array>(array);
        if ((uint)index >= (uint)a.Length)
            throw new IndexOutOfRangeException();

        return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(a), (nint)index * elementSize);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SymbolicTraceHeader* CreateDummyTrace()
    {
        var region = (byte*)NativeMemory.AllocZeroed((nuint)SymbolicTraceHeader.GetRegionSize(1, 0));
        SymbolicTraceHeader.Initialize(region, 1, 0);
        return (SymbolicTraceHeader*)region;
    }

    private readonly struct FieldKey(object? instance, int key) : IEquatable<FieldKey>
    {
        private readonly object? _instance = instance;
        private readonly int _key = key;

        public bool Equals(FieldKey other) => ReferenceEquals(_instance, other._instance) && _key == other._key;

        public override bool Equals(object? obj) => obj is FieldKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_instance is null ? 0 : RuntimeHelpers.GetHashCode(_instance), _key);
    }

    /// <summary>Where the characters of a string come from: character <c>k &lt; Tracked</c> is character <c>Offset + k</c> of the read.</summary>
    private sealed class StringShadow(int readIndex, int offset, int tracked)
    {
        public int ReadIndex { get; } = readIndex;

        /// <summary>The index of the first character in the string of the read, or of its first byte in a read of bytes (<see cref="IsBytes"/>).</summary>
        public int Offset { get; } = offset;
        public int Tracked { get; } = tracked;

        /// <summary>The string is ASCII text of a read of bytes: character <c>k</c> is byte <c>Offset + k</c>.</summary>
        public bool IsBytes { get; init; }
        public int[]? Nodes { get; set; }
    }

    /// <summary>The bytes of the input in an array (see <see cref="RegisterInputMemory"/>).</summary>
    private sealed class InputMemory(byte[] array, int offset, int length, Func<int, long> resolve)
    {
        public byte[] Array { get; } = array;
        public int Offset { get; } = offset;
        public int Length { get; } = length;
        public Func<int, long> Resolve { get; } = resolve;
        public int[]? Nodes { get; set; }
    }

    private sealed class State
    {
        private Frame[] _frames = new Frame[64];

        public int[] Slots = new int[1024];
        public int FrameCount;
        public int FrameBase;
        public int FrameTop;

        public int[] PendingArguments = new int[16];
        public int PendingCount;
        public int PendingKey;
        public int PendingDepth = -1;

        public int ReturnNode;
        public int ReturnKey;
        public int ReturnDepth;

        public Func<int>? ReadCount;
        public int LastReadCount;

        public readonly Dictionary<object, int[]> Arrays = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<FieldKey, int> Fields = [];

        // Strings whose characters come from the input, most recent last (the sources DeriveString searches)
        public readonly Dictionary<string, StringShadow> Strings = new(ReferenceEqualityComparer.Instance);
        public readonly List<string> RecentStrings = [];

        // The bytes of the input: spans (InputMemory) and byte arrays returned by FuzzInput (the sources of DeriveFromBytes)
        public readonly List<InputMemory> InputMemory = [];
        public readonly List<(byte[] Array, int ReadIndex)> InputArrays = [];

        public void AddString(string text, StringShadow shadow)
        {
            if (shadow.Tracked <= 0 || !Strings.TryAdd(text, shadow))
                return;

            if (RecentStrings.Count == MaxTrackedStrings)
            {
                Strings.Remove(RecentStrings[0]);
                RecentStrings.RemoveAt(0);
            }

            RecentStrings.Add(text);
        }

        public int CurrentKey => FrameCount > 0 ? _frames[FrameCount - 1].Key : 0;

        public int Get(int slot)
        {
            var index = FrameBase + slot;
            return (uint)slot < (uint)(FrameTop - FrameBase) ? Slots[index] : 0;
        }

        public void Set(int slot, int node)
        {
            if ((uint)slot < (uint)(FrameTop - FrameBase))
            {
                Slots[FrameBase + slot] = node;
            }
        }

        public void EnsureSlots(int size)
        {
            if (size > Slots.Length)
            {
                Array.Resize(ref Slots, Math.Max(size, Slots.Length * 2));
            }
        }

        public void EnsurePending(int count)
        {
            if (count > PendingArguments.Length)
            {
                Array.Resize(ref PendingArguments, Math.Max(count, PendingArguments.Length * 2));
            }
        }

        public void Prepare(ReadOnlySpan<int> nodes, int methodKey)
        {
            EnsurePending(nodes.Length);
            nodes.CopyTo(PendingArguments);
            PendingCount = nodes.Length;
            PendingKey = methodKey;
            PendingDepth = FrameCount;
        }

        public void PushFrame(int frameBase, int frameTop, int key)
        {
            if (FrameCount == _frames.Length)
            {
                Array.Resize(ref _frames, _frames.Length * 2);
            }

            _frames[FrameCount++] = new Frame(frameBase, frameTop, key);
            FrameBase = frameBase;
            FrameTop = frameTop;
        }

        public void PopFrame()
        {
            FrameCount--;
            if (FrameCount > 0)
            {
                var frame = _frames[FrameCount - 1];
                FrameBase = frame.Base;
                FrameTop = frame.Top;
            }
            else
            {
                FrameBase = 0;
                FrameTop = 0;
            }
        }

        /// <summary>Returns the index of the read just done on the input, or -1 if there was none.</summary>
        public int TakeNewRead()
        {
            var count = ReadCount?.Invoke() ?? 0;
            if (count <= LastReadCount)
                return -1;

            LastReadCount = count;
            return count - 1;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Frame(int Base, int Top, int Key);
}
