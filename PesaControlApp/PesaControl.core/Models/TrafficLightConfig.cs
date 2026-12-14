namespace PesaControl.Core.Models;

public enum TrafficLightColor
{
    Red,
    Yellow,
    Green,
    Off
}

/// <summary>Cómo se manda el color a un semáforo Modbus.</summary>
public enum TrafficLightOutputMode
{
    /// <summary>Una bobina (relé) por luz: la de rojo y la de verde.</summary>
    Coils,
    /// <summary>Un registro donde se escribe un valor por color.</summary>
    Register
}

public class TrafficLightConfig
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DeviceConnectionType ConnectionType { get; set; } = DeviceConnectionType.Serial;

    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;

    public byte SlaveId { get; set; } = 1;
    public TrafficLightOutputMode OutputMode { get; set; } = TrafficLightOutputMode.Coils;

    /// <summary>Modo bobinas: relé de la luz roja y de la verde.</summary>
    public ushort RedCoilAddress { get; set; } = 2;
    public ushort GreenCoilAddress { get; set; } = 3;

    /// <summary>Modo registro: dirección y valor de cada color.</summary>
    public ushort RegisterAddress { get; set; } = 0;
    public ushort RedValue { get; set; } = 1;
    public ushort YellowValue { get; set; } = 2;
    public ushort GreenValue { get; set; } = 3;
    public ushort OffValue { get; set; } = 0;
    public string IpAddress { get; set; } = "192.168.1.201";
    public int TcpPort { get; set; } = 502;

    public bool IsActive { get; set; } = true;
}
