using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace TracingAssertions.Analyzers;

/// <summary>
/// The rows of a <c>[MatrixDataSource]</c> or a <c>[PairwiseDataSource]</c>, as TUnit 1.92.1 builds them from the
/// attributes: the combinations of the values of the parameters, less those equal to a <c>[MatrixExclusion]</c>. A
/// <c>CancellationToken</c> parameter is not part of a row. Pairwise leaves combinations out, but not all but one when
/// more than one is allowed, so both have more than one row in the same cases.
/// </summary>
/// <param name="symbols">The symbols of the compilation.</param>
internal sealed class MatrixRows(TracingSymbols symbols)
{
    /// <summary>The one value that stands for those the analyzer cannot read. It equals no value of an exclusion, so no
    /// exclusion is taken to remove its rows.</summary>
    private static readonly object Unreadable = new();

    /// <summary>How many rows are compared with the exclusions. Only a matrix that repeats values has more rows that are
    /// excluded; it then counts as one with more than one row.</summary>
    private const int MostCompared = 10_000;

    /// <summary>Whether a matrix gives more than one row. The rows are built one by one and no further than the second one
    /// that counts, not at all when a parameter has no value, and no more than <see cref="MostCompared"/> are compared
    /// with the exclusions, so a large matrix costs little more than a small one.</summary>
    /// <param name="attributes">The attributes of the test or of the class, with the data source and the
    /// exclusions.</param>
    /// <param name="parameters">The parameters of the test or of a constructor of the class.</param>
    /// <returns>Whether it does; <see langword="false"/> without a matrix.</returns>
    public bool AreSeveral(ImmutableArray<AttributeData> attributes, ImmutableArray<IParameterSymbol> parameters)
    {
        if (!attributes.Any(attribute => TracingSymbols.Is(attribute.AttributeClass, symbols.MatrixDataSourceAttribute)
            || TracingSymbols.Is(attribute.AttributeClass, symbols.PairwiseDataSourceAttribute)))
        {
            return false;
        }

        var exclusions = attributes
            .Where(attribute => TracingSymbols.Is(attribute.AttributeClass, symbols.MatrixExclusionAttribute))
            .Select(static attribute => Comparable(Listed(attribute.ConstructorArguments.FirstOrDefault())).ToList())
            .ToList();
        IEnumerable<ImmutableArray<object?>> rows = [[]];
        foreach (var parameter in parameters.Where(parameter => !TracingSymbols.Is(parameter.Type, symbols.CancellationToken)))
        {
            var values = Values(parameter);
            if (values.Count is 0)
            {
                return false;
            }

            rows = rows.SelectMany(row => values.Select(row.Add));
        }

        return rows
            .Where((row, index) => index >= MostCompared || !exclusions.Exists(exclusion => exclusion.SequenceEqual(row)))
            .Skip(1)
            .Any();
    }

    /// <summary>Gets the values of a parameter: those its <c>[Matrix(...)]</c> lists, as often as it lists them, or each
    /// once and less the <c>Excluding</c> values when it has those; without listed values, every value of a
    /// <see langword="bool"/> or an enum (see <see cref="EveryValue"/>). Values the analyzer cannot read (those of
    /// <c>[MatrixRange]</c>, <c>[MatrixMethod]</c> and any other class derived from <c>[Matrix]</c>) count as one.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>Its values.</returns>
    private List<object?> Values(IParameterSymbol parameter)
    {
        var matrix = parameter.GetAttributes().FirstOrDefault(attribute => TracingSymbols.DerivesFrom(attribute.AttributeClass, symbols.MatrixAttribute));
        if (matrix is null)
        {
            return EveryValue(parameter.Type, []);
        }

        if (!TracingSymbols.Is(matrix.AttributeClass, symbols.MatrixAttribute)
            && !TracingSymbols.Is(matrix.AttributeClass!.OriginalDefinition, symbols.TypedMatrixAttribute))
        {
            return [Unreadable];
        }

        var listed = Listed(matrix.ConstructorArguments.FirstOrDefault());
        var excluding = matrix.NamedArguments.FirstOrDefault(static named => string.Equals(named.Key, "Excluding", StringComparison.Ordinal)).Value;
        ImmutableArray<TypedConstant> excluded = excluding.IsNull ? [] : excluding.Values;
        if (listed.IsEmpty)
        {
            return EveryValue(parameter.Type, excluded);
        }

        return [.. Comparable(excluding.IsNull ? listed : listed.Except(excluded))];
    }

    /// <summary>Gets every value TUnit gives a <see langword="bool"/> or enum parameter without listed values, and
    /// <see langword="null"/> when it is nullable. TUnit rejects a parameter of another type.</summary>
    /// <param name="type">The type of the parameter.</param>
    /// <param name="excluded">The values of an enum its <c>[Matrix]</c> excludes, which TUnit converts to the number type
    /// of the enum.</param>
    /// <returns>The values.</returns>
    private static List<object?> EveryValue(ITypeSymbol type, ImmutableArray<TypedConstant> excluded)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            return [.. EveryValue(nullable.TypeArguments[0], excluded), null];
        }

        if (type.SpecialType is SpecialType.System_Boolean)
        {
            return [true, false];
        }

        return type.TypeKind is TypeKind.Enum
            ? [.. type.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue).Select(static field => field.ConstantValue)
                .Where(member => !Comparable(excluded).Any(value => Excludes(value, member!))).Distinct()]
            : [Unreadable];
    }

    /// <summary>Gets the values an attribute takes as <c>params object?[]?</c>: the elements, or one
    /// <see langword="null"/> for a <see langword="null"/> array, as TUnit reads it.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The values.</returns>
    private static ImmutableArray<TypedConstant> Listed(TypedConstant argument) => argument.IsNull ? [argument] : argument.Values;

    /// <summary>Whether a value excludes a member of an enum: converted to the number type of the enum, as TUnit does, it
    /// is the member's number. A value that does not convert, for which TUnit throws, excludes none.</summary>
    /// <param name="value">The excluded value.</param>
    /// <param name="member">The number of the member, in the number type of the enum.</param>
    /// <returns>Whether it does.</returns>
    private static bool Excludes(object? value, object member)
    {
        try
        {
            return Equals(Convert.ChangeType(value, member.GetType(), CultureInfo.InvariantCulture), member);
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Gets values to compare as TUnit does (see <see cref="Value"/>).</summary>
    /// <param name="constants">The values in the attribute.</param>
    /// <returns>The values.</returns>
    private static IEnumerable<object?> Comparable(IEnumerable<TypedConstant> constants) => constants.Select(static constant => Value(constant));

    /// <summary>Gets a value to compare as TUnit does: an enum value by its number, and an array, which equals no other
    /// array there, as an object of its own.</summary>
    /// <param name="constant">The value in the attribute.</param>
    /// <returns>The value.</returns>
    private static object? Value(TypedConstant constant)
    {
        if (constant.IsNull)
        {
            return null;
        }

        return constant.Kind is TypedConstantKind.Array ? new object() : constant.Value;
    }
}
