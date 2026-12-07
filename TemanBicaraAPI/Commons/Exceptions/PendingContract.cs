using TemanBicaraAPI.Contracts.ResponseModels.Common;

namespace TemanBicaraAPI.Commons.Exceptions;

public static class PendingContract
{
    public static ApiError Error(string operation) =>
        new("contract_pending", $"Kontrak {operation} belum ditetapkan. Operasi belum dijalankan.");
}
