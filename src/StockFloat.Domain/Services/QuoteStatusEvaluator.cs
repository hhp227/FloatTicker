using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>Decides <see cref="QuoteDataStatus"/> for a quote (research R4, FR-014–FR-017).</summary>
public static class QuoteStatusEvaluator
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(60);

    public static QuoteDataStatus Evaluate(Quote quote, bool providerIsRealTime, MarketSession session, DateTimeOffset now)
    {
        if (quote.IsUnsupported)
        {
            return QuoteDataStatus.Unavailable;
        }

        if (!quote.HasValue)
        {
            return quote.ErrorReason is null ? QuoteDataStatus.Unavailable : QuoteDataStatus.Error;
        }

        // Unknown session is treated as open: better to flag possibly-old data than to hide it.
        var marketMayBeOpen = session != MarketSession.Closed;
        if (marketMayBeOpen && quote.UpdatedAt is { } updated && now - updated >= StaleAfter)
        {
            return QuoteDataStatus.Stale;
        }

        return quote.IsRealTime ?? providerIsRealTime ? QuoteDataStatus.Live : QuoteDataStatus.Delayed;
    }

    public static bool IsFresh(QuoteDataStatus status) => status is QuoteDataStatus.Live or QuoteDataStatus.Delayed;
}
