using MarketData.Abstractions;

namespace MarketData.Core;

public sealed class InstrumentCatalog
{
    private readonly Dictionary<InstrumentId, InstrumentDefinition> _definitionsById = [];
    private readonly Dictionary<InstrumentKey, InstrumentId> _idsByKey = [];
    private readonly Dictionary<string, InstrumentId> _supplierMappings =
        new(StringComparer.OrdinalIgnoreCase);

    public int Count => _definitionsById.Count;

    public InstrumentDefinition AddOrUpdate(InstrumentDefinition instrument)
    {
        if (instrument.Id.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(instrument),
                instrument.Id.Value,
                "Instrument identifiers must be positive.");
        }

        if (_definitionsById.TryGetValue(instrument.Id, out var existingId) &&
            existingId.Key != instrument.Key)
        {
            throw new InvalidOperationException(
                $"Instrument id {instrument.Id.Value} is already assigned to another key.");
        }

        if (_idsByKey.TryGetValue(instrument.Key, out var existingKey) &&
            existingKey != instrument.Id)
        {
            throw new InvalidOperationException(
                $"Instrument key '{instrument.Key}' is already assigned to another id.");
        }

        _definitionsById[instrument.Id] = instrument;
        _idsByKey[instrument.Key] = instrument.Id;
        return instrument;
    }

    public bool TryGet(InstrumentId id, out InstrumentDefinition instrument) =>
        _definitionsById.TryGetValue(id, out instrument!);

    public bool TryGet(InstrumentKey key, out InstrumentDefinition instrument)
    {
        if (_idsByKey.TryGetValue(key, out var id))
        {
            return _definitionsById.TryGetValue(id, out instrument!);
        }

        instrument = null!;
        return false;
    }

    public InstrumentDefinition GetOrAdd(InstrumentDefinition instrument)
    {
        var expectedId = InstrumentIdFactory.Create(instrument.Key);
        if (instrument.Id != expectedId)
        {
            throw new InvalidOperationException(
                $"Instrument id {instrument.Id.Value} does not match the stable id " +
                $"{expectedId.Value} for key '{instrument.Key}'.");
        }

        return AddOrUpdate(instrument);
    }

    public void AddSupplierMapping(SupplierInstrumentMapping mapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.Exchange);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.Symbol);
        if (!_definitionsById.ContainsKey(mapping.Instrument))
        {
            throw new InvalidOperationException(
                $"Instrument {mapping.Instrument.Value} is not present in the catalog.");
        }

        var mappingKey = SupplierMappingKey(
            mapping.Source,
            mapping.Exchange,
            mapping.Symbol);
        if (_supplierMappings.TryGetValue(mappingKey, out var existing) &&
            existing != mapping.Instrument)
        {
            throw new InvalidOperationException(
                $"Supplier symbol '{mapping.Symbol}' from {mapping.Source}/{mapping.Exchange} " +
                "is already assigned to another instrument.");
        }

        _supplierMappings[mappingKey] = mapping.Instrument;
    }

    public bool TryGetSupplierMapping(
        string source,
        string exchange,
        string symbol,
        out InstrumentDefinition instrument)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);

        if (_supplierMappings.TryGetValue(
            SupplierMappingKey(source, exchange, symbol),
            out var id))
        {
            return TryGet(id, out instrument);
        }

        instrument = null!;
        return false;
    }

    public bool TryGetUniqueSupplierMapping(
        string source,
        string symbol,
        out InstrumentDefinition instrument)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        var prefix = source.Trim().ToUpperInvariant() + "|";
        var suffix = "|" + symbol.Trim().ToUpperInvariant();
        InstrumentId? match = null;
        foreach (var mapping in _supplierMappings)
        {
            if (!mapping.Key.StartsWith(prefix, StringComparison.Ordinal) ||
                !mapping.Key.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }

            if (match.HasValue && match.Value != mapping.Value)
            {
                instrument = null!;
                return false;
            }

            match = mapping.Value;
        }

        if (match.HasValue)
        {
            return TryGet(match.Value, out instrument);
        }

        instrument = null!;
        return false;
    }

    private static string SupplierMappingKey(
        string source,
        string exchange,
        string symbol) =>
        $"{source.Trim().ToUpperInvariant()}|{exchange.Trim().ToUpperInvariant()}|" +
        symbol.Trim().ToUpperInvariant();
}
