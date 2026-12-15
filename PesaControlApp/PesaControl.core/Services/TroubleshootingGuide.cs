namespace PesaControl.Core.Services;

/// <summary>
/// Pasos que el operador puede seguir ante un error, según el área que lo registró y el texto del error.
/// Son pasos de primer nivel, en el orden en que conviene probarlos; el último siempre dice a quién llamar.
/// </summary>
public static class TroubleshootingGuide
{
    public const string CallSupport = "Si sigue igual, anote la hora del aviso y llame al soporte técnico (botón «Abrir registro» para ver el detalle).";

    public static IReadOnlyList<string> StepsFor(string area, string message)
    {
        var a = Normalize(area);
        var m = Normalize(message);

        List<string> steps;
        if (a.Contains("bascula"))
            steps = ScaleSteps(m);
        else if (a.Contains("barrera") || a.Contains("semaforo") || a.Contains("automatizacion") || a.Contains("acceso"))
            steps = AccessSteps(m);
        else if (a.Contains("dvr"))
            steps =
            [
                "Compruebe que el DVR esté encendido y conectado a la red (luz del cable de red).",
                "En Configuración › Cámaras pulse «Probar» en la sección del DVR.",
                "Revise la dirección IP, el usuario y la contraseña del DVR. Si se cambió la contraseña en el DVR, escríbala de nuevo aquí."
            ];
        else if (a.Contains("camara"))
            steps =
            [
                "Compruebe que la cámara tenga corriente y su cable de red o USB esté bien conectado.",
                "En la pestaña Cámaras pulse «Conectar» de nuevo.",
                "Si es una cámara IP, revise en Configuración › Cámaras la dirección RTSP, el usuario y la contraseña."
            ];
        else if (a.Contains("foto"))
            steps =
            [
                "El pesaje quedó guardado; solo faltan una o más fotos.",
                "Compruebe que la carpeta de fotos (Configuración › Cámaras) exista y que el disco tenga espacio libre.",
                "Revise que las cámaras estén conectadas antes del próximo pesaje."
            ];
        else if (a.Contains("impres") || a.Contains("ticket"))
            steps =
            [
                "Compruebe que la impresora esté encendida, con papel y sin la tapa abierta.",
                "En Configuración › Tickets revise que esté elegida la impresora correcta.",
                "Vuelva a imprimir el ticket desde Registros."
            ];
        else if (a.Contains("base") || a.Contains("respaldo") || a.Contains("datos"))
            steps =
            [
                "No apague el equipo mientras guarda.",
                "Compruebe que el disco tenga espacio libre.",
                "Cierre y vuelva a abrir el programa. Si el error persiste, no siga pesando hasta hablar con soporte."
            ];
        else if (a.Contains("sap"))
            steps =
            [
                "Los pesajes quedan guardados en PesaControl; solo está pendiente su envío a SAP, que se reintenta solo.",
                "En Configuración › SAP pulse «Probar conexión»: si falla, revise que el servidor SAP esté encendido y que este equipo tenga red.",
                "Si el aviso habla de un dato (orden cerrada, código que no existe), corrija el dato en Catálogos o en SAP y pulse «Reintentar» en la cola de envíos."
            ];
        else if (a.Contains("seguridad"))
            steps =
            [
                "Una contraseña guardada (por ejemplo, la del DVR) no se pudo leer en este equipo.",
                "Escríbala de nuevo en la pantalla de configuración que corresponda y guarde."
            ];
        else if (a.Contains("mop"))
            steps =
            [
                "Revise los grupos de eje y rodados en Configuración › Ejes y MOP y vuelva a guardar.",
                "Mientras tanto el pesaje funciona; solo el control por eje puede no ser correcto."
            ];
        else
            steps = ["Repita la última acción.", "Cierre y vuelva a abrir el programa si el aviso se repite."];

        steps.Add(CallSupport);
        return steps;
    }

    private static List<string> ScaleSteps(string m)
    {
        if (m.Contains("puerto") || Word(m, @"com\s?\d+") || m.Contains("acceso denegado") || m.Contains("access") || m.Contains("en uso"))
            return
            [
                "Cierre cualquier otro programa que use la báscula (por ejemplo, el software anterior o un terminal serie).",
                "Compruebe en Configuración › Báscula que el puerto COM sea el correcto (botón ↻ junto a la lista de puertos).",
                "Desenchufe y vuelva a enchufar el cable USB-serie, espere 5 segundos y pulse «Conectar» en Pesaje."
            ];
        if (m.Contains("tiempo") || m.Contains("timeout") || m.Contains("sin datos") || m.Contains("no responde") || m.Contains("trama"))
            return
            [
                "Compruebe que el indicador de la báscula esté encendido y muestre el peso.",
                "Revise que el cable entre el indicador y el PC esté firme en ambos extremos.",
                "En Configuración › Báscula abra la lectura en vivo: si no llegan datos, revise la velocidad (baudios) y el protocolo del indicador."
            ];
        return
        [
            "Compruebe que el indicador de la báscula esté encendido y muestre el peso.",
            "Revise el cable entre el indicador y el PC y pulse «Conectar» en Pesaje.",
            "Si no conecta, revise el puerto COM y la velocidad en Configuración › Báscula."
        ];
    }

    private static List<string> AccessSteps(string m)
    {
        var steps = new List<string>
        {
            "Por seguridad el semáforo queda en rojo y la barrera no se mueve sola hasta que el equipo responda.",
            "Compruebe que el módulo de barrera y semáforo tenga corriente y su cable (USB, serie o red) esté conectado.",
            "En la pestaña Control pulse «Conectar» del equipo."
        };
        if (m.Contains("modbus") || m.Contains("tcp") || Word(m, "red|ip"))
            steps.Add("Si es un módulo de red, revise la dirección IP y el puerto en Configuración › Control.");
        else
            steps.Add("Si es un equipo serie o Arduino, revise el puerto COM en Configuración › Control.");
        steps.Add("Mientras tanto puede abrir y cerrar la barrera con los botones manuales de la pestaña Control.");
        return steps;
    }

    private static bool Word(string text, string pattern)
        => System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b({pattern})\b");

    private static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var lower = text.ToLowerInvariant();
        return lower
            .Replace('á', 'a').Replace('é', 'e').Replace('í', 'i')
            .Replace('ó', 'o').Replace('ú', 'u').Replace('ü', 'u');
    }
}
