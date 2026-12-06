using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting;

/// <summary>Describes one read done on a <see cref="FuzzInput"/>: which bytes were consumed and how they were interpreted.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct FuzzInputRead(int Offset, int Length, FuzzInputReadKind Kind, long Minimum = 0, long Maximum = 0);
