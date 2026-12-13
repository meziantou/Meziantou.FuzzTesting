using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting;

/// <summary>Describes one read done on a <see cref="FuzzInput"/>: which bytes were consumed and how they were interpreted.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct FuzzInputRead(int Offset, int Length, FuzzInputReadKind Kind, long Minimum = 0, long Maximum = 0)
{
    internal const long LosslessStringMarker = 1;

    /// <summary>The read is a string decoded with <see cref="LosslessUtf8Encoding"/>. <see cref="Minimum"/>, which has no meaning for a string, is then 1.</summary>
    public bool IsLosslessString => Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString && Minimum == LosslessStringMarker;
}
