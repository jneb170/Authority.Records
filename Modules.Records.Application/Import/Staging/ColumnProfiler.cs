using System.Text.RegularExpressions;
using Modules.Records.Domain.Entities.Import;

namespace Modules.Records.Application.Import.Staging;

/// <summary>
/// Builds the column profiles of a file as its rows go by (roadmap 3.2, "Profile"): one pass, bounded memory. A
/// column's values are remembered only while it still looks like a code column; past
/// <see cref="ImportColumnProfile.ListedValuesLimit"/> distinct values they are dropped and only counted, and the
/// values are listed in the profile only for a column that repeats them.
/// </summary>
internal sealed partial class ColumnProfiler
{
    private readonly Column[] _columns;

    public ColumnProfiler(IReadOnlyList<string> headers)
        => _columns = headers.Select(h => new Column(h)).ToArray();

    /// <summary>Counts one well-formed row (as many values as headers).</summary>
    public void Add(IReadOnlyList<string> values)
    {
        for (var i = 0; i < _columns.Length && i < values.Count; i++)
            _columns[i].Add(values[i]);
    }

    public IReadOnlyList<ImportColumnProfile> Build(ImportSourceFile file)
        => _columns.Select((c, i) => c.Build(file, i)).ToList();

    /// <summary>A date written the ways record systems write them, alone or followed by a time.</summary>
    [GeneratedRegex(@"^(\d{4}[-/.]\d{1,2}[-/.]\d{1,2}|\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}|(19|20)\d{2}(0[1-9]|1[0-2])(0[1-9]|[12]\d|3[01]))([ T]\d{1,2}:\d{2}.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex DateLike();

    /// <summary>A Social Security number as it is usually written, anywhere in the text, or a value of exactly nine digits.</summary>
    [GeneratedRegex(@"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)|^\d{9}$", RegexOptions.CultureInvariant)]
    private static partial Regex SsnLike();

    private sealed class Column(string header)
    {
        private Dictionary<string, long>? _valueCounts = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string>? _distinct;
        private long _nonBlank;
        private int _distinctCount;
        private bool _capped;
        private int _minLength = int.MaxValue;
        private int _maxLength;
        private long _dateLike;
        private long _ssnLike;

        public void Add(string value)
        {
            var text = value.Trim();
            if (text.Length == 0)
                return;

            _nonBlank++;
            _minLength = Math.Min(_minLength, text.Length);
            _maxLength = Math.Max(_maxLength, text.Length);
            if (text.Length <= 40 && DateLike().IsMatch(text))
                _dateLike++;
            if (SsnLike().IsMatch(text))
                _ssnLike++;

            if (_valueCounts is not null)
            {
                _valueCounts[text] = _valueCounts.GetValueOrDefault(text) + 1;
                _distinctCount = _valueCounts.Count;
                if (_valueCounts.Count > ImportColumnProfile.ListedValuesLimit)
                {
                    // No longer a code column: stop remembering what the values are with their counts.
                    _distinct = new HashSet<string>(_valueCounts.Keys, StringComparer.OrdinalIgnoreCase);
                    _valueCounts = null;
                }
            }
            else if (_distinct is not null && _distinct.Add(text))
            {
                _distinctCount = _distinct.Count;
                if (_distinct.Count > ImportColumnProfile.DistinctCountLimit)
                {
                    _distinctCount = ImportColumnProfile.DistinctCountLimit;
                    _capped = true;
                    _distinct = null; // stop counting; forget the values
                }
            }
        }

        public ImportColumnProfile Build(ImportSourceFile file, int ordinal)
            => ImportColumnProfile.For(
                file,
                ordinal,
                header,
                _nonBlank,
                _distinctCount,
                _capped,
                _nonBlank == 0 ? 0 : _minLength,
                _maxLength,
                _dateLike,
                _ssnLike,
                LooksLikeCodes
                    ? _valueCounts!
                        .OrderByDescending(v => v.Value)
                        .ThenBy(v => v.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(v => new ImportValueCount(v.Key, v.Value))
                        .ToList()
                    : null);

        /// <summary>
        /// A code column has few distinct values and repeats them: on average each is used at least twice. Without
        /// the second test every column of a small file would qualify, and the profile would list its names. A
        /// column holding anything SSN-shaped never lists its values.
        /// </summary>
        private bool LooksLikeCodes
            => _valueCounts is not null && _ssnLike == 0 && _valueCounts.Count * 2L <= _nonBlank;
    }
}
