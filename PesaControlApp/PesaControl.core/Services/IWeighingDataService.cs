using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

public interface IWeighingDataService
{
    Task<WeighingRecord> CreateAsync(WeighingRecord record);
    /// <summary>Guarda los datos del pesaje, salvo las fotos (ver <see cref="SetPhotosAsync"/>).</summary>
    Task UpdateAsync(WeighingRecord record);
    /// <summary>Guarda solo la lista de fotos de entrada o de salida de un pesaje.</summary>
    Task SetPhotosAsync(int recordId, bool exit, string? photos);
    /// <summary>
    /// Anula un pesaje abierto: conserva el ticket y guarda motivo, usuario y fecha. Falla si falta el motivo
    /// o si el pesaje ya se completó o anuló.
    /// </summary>
    Task<WeighingRecord> CancelAsync(int recordId, string reason, string cancelledBy);
    Task<WeighingRecord?> GetByIdAsync(int id);
    Task<WeighingRecord?> GetByTicketNumberAsync(string ticketNumber);
    Task<WeighingRecord?> GetActiveByPlateAsync(string plate);
    Task<List<WeighingRecord>> GetActiveAsync();
    Task<List<WeighingRecord>> GetTodayAsync();

    Task<List<Product>> GetProductsAsync();
    Task<List<Company>> GetCompaniesAsync();
    Task<List<Operator>> GetOperatorsAsync();
    Task<List<Driver>> GetDriversAsync();
}
