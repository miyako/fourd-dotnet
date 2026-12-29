using System.Collections;
using System.Data.Common;

namespace Fourd.Data;

/// <summary>The parameters of a command.</summary>
public sealed class FourdParameterCollection : DbParameterCollection, IReadOnlyList<FourdParameter>
{
    private readonly List<FourdParameter> _items = [];

    internal FourdParameterCollection()
    {
    }

    /// <inheritdoc/>
    public override int Count => _items.Count;

    /// <inheritdoc/>
    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    /// <inheritdoc cref="DbParameterCollection.this[int]"/>
    public new FourdParameter this[int index]
    {
        get => _items[index];
        set => _items[index] = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <inheritdoc cref="DbParameterCollection.this[string]"/>
    public new FourdParameter this[string parameterName]
    {
        get => _items[Require(parameterName)];
        set => _items[Require(parameterName)] = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Adds a parameter whose type follows from its value.</summary>
    /// <param name="parameterName">With or without the @. Empty for a ?.</param>
    /// <param name="value">Use <see cref="DBNull"/> for NULL.</param>
    public FourdParameter AddWithValue(string? parameterName, object? value) => Add(new FourdParameter(parameterName, value));

    /// <summary>Adds a parameter.</summary>
    public FourdParameter Add(FourdParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        _items.Add(parameter);
        return parameter;
    }

    /// <inheritdoc/>
    public override int Add(object value)
    {
        _items.Add(Cast(value));
        return _items.Count - 1;
    }

    /// <inheritdoc/>
    public override void AddRange(Array values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var value in values)
        {
            Add(value!);
        }
    }

    /// <inheritdoc/>
    public override void Clear() => _items.Clear();

    /// <inheritdoc/>
    public override bool Contains(object value) => IndexOf(value) >= 0;

    /// <inheritdoc/>
    public override bool Contains(string value) => IndexOf(value) >= 0;

    /// <inheritdoc/>
    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    /// <inheritdoc/>
    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<FourdParameter> IEnumerable<FourdParameter>.GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc/>
    public override int IndexOf(object value) => value is FourdParameter parameter ? _items.IndexOf(parameter) : -1;

    /// <inheritdoc/>
    public override int IndexOf(string parameterName)
    {
        if (parameterName is null)
        {
            return -1;
        }
        var bare = parameterName.StartsWith('@') ? parameterName[1..] : parameterName;
        return _items.FindIndex(p => string.Equals(p.BareName, bare, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc/>
    public override void Insert(int index, object value) => _items.Insert(index, Cast(value));

    /// <inheritdoc/>
    public override void Remove(object value) => _items.Remove(Cast(value));

    /// <inheritdoc/>
    public override void RemoveAt(int index) => _items.RemoveAt(index);

    /// <inheritdoc/>
    public override void RemoveAt(string parameterName) => _items.RemoveAt(Require(parameterName));

    /// <inheritdoc/>
    protected override DbParameter GetParameter(int index) => _items[index];

    /// <inheritdoc/>
    protected override DbParameter GetParameter(string parameterName) => this[parameterName];

    /// <inheritdoc/>
    protected override void SetParameter(int index, DbParameter value) => _items[index] = Cast(value);

    /// <inheritdoc/>
    protected override void SetParameter(string parameterName, DbParameter value) => _items[Require(parameterName)] = Cast(value);

    /// <summary>The parameter for an @name of the statement.</summary>
    internal FourdParameter Find(string bareName)
    {
        foreach (var item in _items)
        {
            if (string.Equals(item.BareName, bareName, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }
        throw new InvalidOperationException($"The command text uses @{bareName}, but there is no parameter of that name.");
    }

    /// <summary>The parameter for a ? of the statement.</summary>
    internal FourdParameter At(int position) => position < _items.Count
        ? _items[position]
        : throw new InvalidOperationException($"The command text has more question marks than the {_items.Count} parameters.");

    private int Require(string parameterName)
    {
        var index = IndexOf(parameterName);
        return index >= 0 ? index : throw new ArgumentException($"There is no parameter named {parameterName}.", nameof(parameterName));
    }

    private static FourdParameter Cast(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value as FourdParameter ?? throw new InvalidCastException($"Expected a FourdParameter, not a {value.GetType()}.");
    }
}
