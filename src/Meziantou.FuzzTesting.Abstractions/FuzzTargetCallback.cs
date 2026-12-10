namespace Meziantou.FuzzTesting;

/// <summary>The code of a <see cref="FuzzTargetDefinition">fuzz target defined at run time</see>: it gets the whole input.</summary>
public delegate void FuzzTargetCallback(ReadOnlySpan<byte> data);
