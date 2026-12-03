namespace PesaControl.Core.Models;

public enum DeviceConnectionType
{
    Serial,
    ModbusRTU,
    ModbusTCP
}

public class BarrierConfig
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DeviceConnectionType ConnectionType { get; set; } = DeviceConnectionType.Serial;

    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;

    public byte SlaveId { get; set; } = 1;
    /// <summary>Modbus: bobina (coil) que abre la barrera.</summary>
    public ushort CoilAddress { get; set; } = 0;

    /// <summary>
    /// Modbus: 0 = la bobina queda activada mientras la barrera está abierta (contacto mantenido).
    /// Mayor que 0 = pulso de ese largo en ms en la bobina de abrir o en la de cerrar (barreras con contactos de pulso).
    /// </summary>
    public int PulseMs { get; set; } = 0;

    /// <summary>Modbus, solo en modo pulso: bobina que cierra la barrera.</summary>
    public ushort CloseCoilAddress { get; set; } = 1;
    public string IpAddress { get; set; } = "192.168.1.200";
    public int TcpPort { get; set; } = 502;

    public bool IsActive { get; set; } = true;
}
