using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>
/// The status-bar "Updated" time: the <b>oldest</b> receive time among visible fresh quotes, so every value on
/// screen is at least that recent (ui-contract "갱신 시각 표시 규칙", constitution I). Stale/N/A/ERR rows carry
/// their own badge and are excluded.
/// </summary>
public static class DisplayedUpdateTime
{
    public static DateTimeOffset? Select(IEnumerable<Quote> visibleQuotes)
    {
        DateTimeOffset? oldest = null;
        foreach (var q in visibleQuotes)
        {
            if (q.HasValue && QuoteStatusEvaluator.IsFresh(q.DataStatus) && q.UpdatedAt is { } t && (oldest is null || t < oldest))
            {
                oldest = t;
            }
        }

        return oldest;
    }
}
