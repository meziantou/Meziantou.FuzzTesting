using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

/// <summary>The <see cref="IFuzzMutator"/> of a fuzz target, given with <see cref="FuzzMutatorAttribute"/>.</summary>
public sealed class CustomMutator
{
    private readonly IFuzzMutator _mutator;

    private CustomMutator(IFuzzMutator mutator, FuzzMutatorAttribute attribute, bool supportsCrossOver)
    {
        _mutator = mutator;
        Attribute = attribute;
        SupportsCrossOver = supportsCrossOver;
    }

    public FuzzMutatorAttribute Attribute { get; }

    /// <summary>The type implements <see cref="IFuzzMutator.CrossOver"/>.</summary>
    public bool SupportsCrossOver { get; }

    /// <summary>
    /// Returns the attribute of the target: on the method, else on its class. Doesn't create the mutator.
    /// </summary>
    public static FuzzMutatorAttribute? GetAttribute(FuzzTargetDescriptor target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Definition is not null)
            return null;

        return target.Method.GetCustomAttribute<FuzzMutatorAttribute>() ?? target.Method.DeclaringType?.GetCustomAttribute<FuzzMutatorAttribute>();
    }

    /// <summary>Creates the mutator of the target, or returns <see langword="null"/> if it has none.</summary>
    /// <exception cref="FuzzTargetException">The mutator type is invalid, or its constructor threw.</exception>
    public static CustomMutator? Create(FuzzTargetDescriptor target)
    {
        var attribute = GetAttribute(target);
        if (attribute is null)
            return null;

        var type = attribute.MutatorType;
        if (!typeof(IFuzzMutator).IsAssignableFrom(type) || type.IsAbstract || type.IsInterface)
            throw new FuzzTargetException($"The mutator '{type.FullName}' of fuzz target '{target.FullName}' must be a class implementing {nameof(IFuzzMutator)}.");

        if (type.GetConstructor(Type.EmptyTypes) is null)
            throw new FuzzTargetException($"The mutator '{type.FullName}' of fuzz target '{target.FullName}' must have a public parameterless constructor.");

        if (double.IsNaN(attribute.Probability) || attribute.Probability is < 0 or > 1)
            throw new FuzzTargetException($"The probability of the mutator of fuzz target '{target.FullName}' must be between 0 and 1.");

        IFuzzMutator mutator;
        try
        {
            mutator = (IFuzzMutator)Activator.CreateInstance(type)!;
        }
        catch (TargetInvocationException ex)
        {
            throw new FuzzTargetException($"The constructor of the mutator '{type.FullName}' threw: {ex.InnerException}", ex);
        }

        return new CustomMutator(mutator, attribute, ImplementsCrossOver(type));
    }

    /// <summary>
    /// Mutates <c>buffer[..size]</c> (or combines it with <paramref name="other"/> into
    /// <paramref name="buffer"/> with <paramref name="crossOver"/>) and returns the new size.
    /// <paramref name="buffer"/> holds the input and has room for <paramref name="maxSize"/> bytes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mutator returned an invalid size.</exception>
    public int Mutate(Span<byte> buffer, int size, int maxSize, ReadOnlySpan<byte> other, bool crossOver, int seed)
    {
        maxSize = Math.Clamp(maxSize, size, buffer.Length);
        var random = new Random(seed);
        var data = buffer[..maxSize];
        if (crossOver && SupportsCrossOver)
        {
            // The first input is copied: the output may overlap it
            var input = data[..size].ToArray();
            var result = _mutator.CrossOver(input, other, data, random);
            if (result != -1)
                return Validate(result, maxSize, nameof(IFuzzMutator.CrossOver));

            input.CopyTo(data);
        }

        return Validate(_mutator.Mutate(data, size, maxSize, random), maxSize, nameof(IFuzzMutator.Mutate));
    }

    private int Validate(int size, int maxSize, string method)
    {
        if (size < 0 || size > maxSize)
            throw new InvalidOperationException($"{_mutator.GetType().FullName}.{method} returned {size}: the size must be between 0 and {maxSize}.");

        return size;
    }

    private static bool ImplementsCrossOver(Type type)
    {
        var map = type.GetInterfaceMap(typeof(IFuzzMutator));
        for (var i = 0; i < map.InterfaceMethods.Length; i++)
        {
            if (map.InterfaceMethods[i].Name == nameof(IFuzzMutator.CrossOver))
                return map.TargetMethods[i].DeclaringType != typeof(IFuzzMutator);
        }

        return false;
    }
}
