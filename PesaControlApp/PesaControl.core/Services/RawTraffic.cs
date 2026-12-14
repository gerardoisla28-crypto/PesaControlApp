namespace PesaControl.Core.Services;

/// <summary>Bytes que pasaron por el puerto o la conexión de la báscula, tal cual, para verlos en la lectura en vivo.</summary>
public sealed record RawTraffic(byte[] Data, bool Sent, DateTime At)
{
    public static RawTraffic Received(byte[] data, int offset, int count) => new(data.AsSpan(offset, count).ToArray(), false, DateTime.Now);
    public static RawTraffic Written(byte[] data) => new((byte[])data.Clone(), true, DateTime.Now);
}

/// <summary>Protocolo que informa los bytes crudos que envía y recibe (no todos los protocolos fijos lo hacen).</summary>
public interface IRawTrafficSource
{
    event EventHandler<RawTraffic>? RawTraffic;
}
