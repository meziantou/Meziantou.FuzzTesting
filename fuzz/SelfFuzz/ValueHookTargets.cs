using System.Numerics;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class ValueHookTargets
{
    /// <summary>The hooks of the comparisons of dates, numbers, GUIDs... do what the operators and the methods do.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    public static void Comparisons(FuzzInput input)
    {
        var type = input.ReadByte() % 24;
        var flags = input.ReadByte();
        switch (type)
        {
            case 0:
                var guid = input.ReadGuid();
                var otherGuid = Same(flags) ? guid : input.ReadGuid();
                Operators(guid, otherGuid, [guid == otherGuid, guid != otherGuid, guid < otherGuid, guid <= otherGuid, guid > otherGuid, guid >= otherGuid]);
                Methods(guid, otherGuid);
                break;
            case 1:
                var date = input.ReadDateTime();
                var otherDate = Same(flags) ? date : input.ReadDateTime();
                Operators(date, otherDate, [date == otherDate, date != otherDate, date < otherDate, date <= otherDate, date > otherDate, date >= otherDate]);
                Methods(date, otherDate);
                HookAssert.Same("Compare", () => DateTime.Compare(date, otherDate), site => CmpLog.ValueCompare(date, otherDate, site));
                break;
            case 2:
                var offset = input.ReadDateTimeOffset();
                var otherOffset = Same(flags) ? offset : input.ReadDateTimeOffset();
                Operators(offset, otherOffset, [offset == otherOffset, offset != otherOffset, offset < otherOffset, offset <= otherOffset, offset > otherOffset, offset >= otherOffset]);
                Methods(offset, otherOffset);
                HookAssert.Same("Compare", () => DateTimeOffset.Compare(offset, otherOffset), site => CmpLog.ValueCompare(offset, otherOffset, site));
                break;
            case 3:
                var day = DateOnly.FromDateTime(input.ReadDateTime());
                var otherDay = Same(flags) ? day : DateOnly.FromDateTime(input.ReadDateTime());
                Operators(day, otherDay, [day == otherDay, day != otherDay, day < otherDay, day <= otherDay, day > otherDay, day >= otherDay]);
                Methods(day, otherDay);
                break;
            case 4:
                var time = TimeOnly.FromDateTime(input.ReadDateTime());
                var otherTime = Same(flags) ? time : TimeOnly.FromDateTime(input.ReadDateTime());
                Operators(time, otherTime, [time == otherTime, time != otherTime, time < otherTime, time <= otherTime, time > otherTime, time >= otherTime]);
                Methods(time, otherTime);
                break;
            case 5:
                var span = input.ReadTimeSpan();
                var otherSpan = Same(flags) ? span : input.ReadTimeSpan();
                Operators(span, otherSpan, [span == otherSpan, span != otherSpan, span < otherSpan, span <= otherSpan, span > otherSpan, span >= otherSpan]);
                Methods(span, otherSpan);
                HookAssert.Same("Compare", () => TimeSpan.Compare(span, otherSpan), site => CmpLog.ValueCompare(span, otherSpan, site));
                break;
            case 6:
                var number = input.ReadDecimal();
                var otherNumber = Same(flags) ? number : input.ReadDecimal();
                Operators(number, otherNumber, [number == otherNumber, number != otherNumber, number < otherNumber, number <= otherNumber, number > otherNumber, number >= otherNumber]);
                Methods(number, otherNumber);
                HookAssert.Same("Compare", () => decimal.Compare(number, otherNumber), site => CmpLog.ValueCompare(number, otherNumber, site));
                break;
            case 7:
                var integer = input.ReadInt128();
                var otherInteger = Same(flags) ? integer : input.ReadInt128();
                Operators(integer, otherInteger, [integer == otherInteger, integer != otherInteger, integer < otherInteger, integer <= otherInteger, integer > otherInteger, integer >= otherInteger]);
                Methods(integer, otherInteger);
                break;
            case 8:
                var unsigned = input.ReadUInt128();
                var otherUnsigned = Same(flags) ? unsigned : input.ReadUInt128();
                Operators(unsigned, otherUnsigned, [unsigned == otherUnsigned, unsigned != otherUnsigned, unsigned < otherUnsigned, unsigned <= otherUnsigned, unsigned > otherUnsigned, unsigned >= otherUnsigned]);
                Methods(unsigned, otherUnsigned);
                break;
            case 9:
                var big = new BigInteger(input.ReadVariableLengthBytes());
                var otherBig = Same(flags) ? big : new BigInteger(input.ReadVariableLengthBytes());
                Operators(big, otherBig, [big == otherBig, big != otherBig, big < otherBig, big <= otherBig, big > otherBig, big >= otherBig]);
                Methods(big, otherBig);
                HookAssert.Same("Compare", () => BigInteger.Compare(big, otherBig), site => CmpLog.ValueCompare(big, otherBig, site));
                break;
            case 10:
                Methods(input.ReadHalf(), input.ReadHalf());
                break;
            case 11:
                Methods(input.ReadSingle(), input.ReadSingle());
                break;
            case 12:
                Methods(input.ReadDouble(), input.ReadDouble());
                break;
            case 13:
                Methods(input.ReadByte(), input.ReadByte());
                break;
            case 14:
                Methods(input.ReadSByte(), input.ReadSByte());
                break;
            case 15:
                Methods(input.ReadInt16(), input.ReadInt16());
                break;
            case 16:
                Methods(input.ReadUInt16(), input.ReadUInt16());
                break;
            case 17:
                Methods(input.ReadInt32(), input.ReadInt32());
                break;
            case 18:
                Methods(input.ReadUInt32(), input.ReadUInt32());
                break;
            case 19:
                Methods(input.ReadInt64(), input.ReadInt64());
                break;
            case 20:
                Methods(input.ReadUInt64(), input.ReadUInt64());
                break;
            case 21:
                var version = ReadVersion(input, isNull: (flags & 6) == 6);
                var otherVersion = Same(flags) ? version : ReadVersion(input, isNull: (flags & 0x18) == 0x18);
                Operators(version, otherVersion, [version! == otherVersion!, version! != otherVersion!, version! < otherVersion!, version! <= otherVersion!, version! > otherVersion!, version! >= otherVersion!]);
                HookAssert.Same("Equals", () => version!.Equals(otherVersion), site => CmpLog.ObjectValueEquals(version!, otherVersion, site));
                HookAssert.Same("CompareTo", () => version!.CompareTo(otherVersion), site => CmpLog.ObjectValueCompareTo(version!, otherVersion, site));
                break;
            default:
                var uri = ReadUri(input, isNull: (flags & 6) == 6);
                var otherUri = ReadUri(input, isNull: (flags & 0x18) == 0x18);
                HookAssert.Same("==", () => uri == otherUri, site => CmpLog.UriEquality(uri, otherUri, site));
                HookAssert.Same("!=", () => uri != otherUri, site => CmpLog.UriInequality(uri, otherUri, site));
                break;
        }
    }

    /// <summary>The comparison recorded for floating-point numbers has the result of the IL instruction.</summary>
    [FuzzTarget(MaxLength = 32)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    public static void FloatingPoints(FuzzInput input)
    {
        var kinds = (CmpKind[])
        [
            CmpKind.Equal, CmpKind.NotEqual, CmpKind.LessThan, CmpKind.LessThanOrEqual, CmpKind.GreaterThan, CmpKind.GreaterThanOrEqual,
            CmpKind.LessThanUnsigned, CmpKind.LessThanOrEqualUnsigned, CmpKind.GreaterThanUnsigned, CmpKind.GreaterThanOrEqualUnsigned,
        ];
        var kind = kinds[input.ReadByte() % kinds.Length];
        var isSingle = input.ReadBoolean();
        var a = isSingle ? input.ReadSingle() : input.ReadDouble();
        var b = isSingle ? input.ReadSingle() : input.ReadDouble();
        var expected = kind switch
        {
            CmpKind.Equal => a == b,
            CmpKind.NotEqual => a != b,
            CmpKind.LessThan => a < b,
            CmpKind.LessThanOrEqual => a <= b,
            CmpKind.GreaterThan => a > b,
            CmpKind.GreaterThanOrEqual => a >= b,

            // clt.un, bge.un...: true for NaN
            CmpKind.LessThanUnsigned => !(a >= b),
            CmpKind.LessThanOrEqualUnsigned => !(a > b),
            CmpKind.GreaterThanUnsigned => !(a <= b),
            _ => !(a < b),
        };

        CmpLogTable.Reset();
        CmpLog.CompareFloat(a, b, site: 0, (int)kind);
        foreach (var entry in CmpLogTable.Read())
        {
            if (entry.Result != 0 != expected)
                throw new InvalidOperationException($"{a:R} {kind} {b:R} is recorded as {entry.Result}");
        }
    }

    private static bool Same(byte flags) => (flags & 1) != 0;

    // The results of the operators: these types have no common interface for them
    private static void Operators<T>(T? a, T? b, bool[] expected)
        where T : IEquatable<T>, IComparable<T>
    {
        HookAssert.Same("==", () => expected[0], site => CmpLog.ValueEquality(a, b, site));
        HookAssert.Same("!=", () => expected[1], site => CmpLog.ValueInequality(a, b, site));
        HookAssert.Same("<", () => expected[2], site => CmpLog.ValueLessThan(a, b, site));
        HookAssert.Same("<=", () => expected[3], site => CmpLog.ValueLessThanOrEqual(a, b, site));
        HookAssert.Same(">", () => expected[4], site => CmpLog.ValueGreaterThan(a, b, site));
        HookAssert.Same(">=", () => expected[5], site => CmpLog.ValueGreaterThanOrEqual(a, b, site));
    }

    private static void Methods<T>(T a, T b)
        where T : struct, IEquatable<T>, IComparable<T>
    {
        HookAssert.Same("Equals", () => a.Equals(b), site => CmpLog.ValueEquals(a, b, site));
        HookAssert.Same("CompareTo", () => a.CompareTo(b), site => CmpLog.ValueCompareTo(a, b, site));
    }

    private static Version? ReadVersion(FuzzInput input, bool isNull)
    {
        var major = input.ReadInt32() & int.MaxValue;
        var minor = (int)input.ReadByte();
        var build = (int)input.ReadSByte();
        var revision = (int)input.ReadSByte();
        if (isNull)
            return null;

        return (build, revision) switch
        {
            ( < 0, _) => new Version(major, minor),
            (_, < 0) => new Version(major, minor, build),
            _ => new Version(major, minor, build, revision),
        };
    }

    private static Uri? ReadUri(FuzzInput input, bool isNull)
    {
        var text = (input.ReadBoolean() ? "http://" : "") + input.ReadString();
        return isNull || !Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var result) ? null : result;
    }
}
