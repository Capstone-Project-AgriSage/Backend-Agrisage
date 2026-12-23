using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;

namespace AgriSage.IntegrationTests;

// Existing workflow fixtures supply the review fields now required by manual posting.
internal static class ManualDebtTestExtensions
{
    internal static async Task<DebtEntryResponse> ReviewedManualAsync(this IDebtService service, Guid farmer,
        ManualDebtEntryRequest request, CancellationToken token)
    {
        decimal balance = 0;
        try { balance = (await service.AccountAsync(farmer, token)).CurrentBalance; }
        catch (NotFoundException) { }
        return await service.ManualAsync(farmer, request with
        {
            IncurredOn = request.IncurredOn ?? new DateOnly(2020, 1, 1),
            ExpectedBalance = request.ExpectedBalance ?? balance,
        }, token);
    }
}
