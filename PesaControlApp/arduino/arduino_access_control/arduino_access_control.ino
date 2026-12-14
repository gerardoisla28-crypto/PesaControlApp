/*
 * PesaControl - Arduino Access Control
 * Controla barrera (servo) y semáforo (2 relés) via serial.
 * Protocolo ASCII a 9600 baud, una orden por línea:
 *   OPEN / CLOSE / STATUS  → barrera
 *   RED / GRN / OFF / YEL / COLOR → semáforo
 *   CAPS → el equipo dice qué tiene instalado: CAPS;BARRIER=1;LIGHT=1;WDT=1
 *         (PesaControl lo usa para comprobar que hay un equipo y mostrar solo
 *          las salidas que existen)
 *   PING → PONG (pulso de vida de la app); PONG;RED si el vigilante actuó desde el último PING
 *   WDT n → arma el vigilante: si pasan n segundos sin ninguna orden de la app,
 *           el semáforo pasa a ROJO solo (la barrera no se mueve). WDT 0 lo desarma.
 *           Responde WDT;n
 *
 * Conexiones:
 *   D3 → IN1 Relay → Luz ROJA (220V)
 *   D4 → IN2 Relay → Luz VERDE (220V)
 *   D5 → Servo motor (señal naranja)
 *   Relays activos en LOW (LOW = enciende, HIGH = apaga)
 */

#include <Servo.h>

const int PIN_RED   = 3;    // D3 → relay rojo
const int PIN_GREEN = 4;    // D4 → relay verde
const int PIN_SERVO = 5;    // D5 → servo (naranja)

// ── Qué salidas tiene instaladas ESTE equipo ──
// Poner en false la que no esté conectada. Así PesaControl solo muestra la activa.
const bool HAS_BARRIER = true;   // servo de la barrera
const bool HAS_LIGHT   = true;   // semáforo (2 relés)

const int ANGLE_OPEN  = 180;
const int ANGLE_CLOSE = 0;

Servo barrierServo;
String currentBarrierStatus = "CLOSE";
String currentColor = "OFF";

// ── Vigilante: rojo si la app deja de comunicarse ──
unsigned long watchdogMs = 0;        // 0 = desarmado
unsigned long lastCommandAt = 0;
bool watchdogTripped = false;

// La orden se acumula hasta el fin de línea: a 9600 baud puede llegar en varias vueltas de loop()
String lineBuffer = "";

void setRed() {
    digitalWrite(PIN_GREEN, HIGH);   // verde OFF
    digitalWrite(PIN_RED, LOW);      // rojo ON (LOW activa relay)
    currentColor = "RED";
}

void setup() {
    if (HAS_LIGHT) {
        pinMode(PIN_RED, OUTPUT);
        pinMode(PIN_GREEN, OUTPUT);

        // Apagar relays (HIGH = OFF para relays activos en LOW)
        digitalWrite(PIN_RED, HIGH);
        digitalWrite(PIN_GREEN, HIGH);
    }

    if (HAS_BARRIER) {
        barrierServo.attach(PIN_SERVO);
        barrierServo.write(ANGLE_CLOSE);
    }

    Serial.begin(9600);
}

void loop() {
    // Vigilante: sin noticias de la app durante el tiempo armado → rojo
    if (HAS_LIGHT && watchdogMs > 0 && !watchdogTripped && millis() - lastCommandAt > watchdogMs) {
        setRed();
        watchdogTripped = true;
    }

    while (Serial.available() > 0) {
        char c = Serial.read();
        if (c == '\n' || c == '\r') {
            if (lineBuffer.length() > 0) {
                handleCommand(lineBuffer);
                lineBuffer = "";
            }
        } else if (lineBuffer.length() < 32) {
            lineBuffer += c;
        }
    }
}

void handleCommand(String cmd) {
    cmd.trim();
    cmd.toUpperCase();
    lastCommandAt = millis();
    bool wasTripped = watchdogTripped;
    watchdogTripped = false;

    // ── Identificación: qué salidas hay instaladas ──
    if (cmd == "CAPS") {
        Serial.print("CAPS;BARRIER=");
        Serial.print(HAS_BARRIER ? 1 : 0);
        Serial.print(";LIGHT=");
        Serial.print(HAS_LIGHT ? 1 : 0);
        Serial.println(";WDT=1");
    }
    // ── Pulso de vida y vigilante ──
    else if (cmd == "PING") {
        // PONG;RED avisa que el vigilante actuó: la app debe volver a mandar el color que corresponde
        Serial.println(wasTripped ? "PONG;RED" : "PONG");
    }
    else if (cmd.startsWith("WDT")) {
        long seconds = cmd.substring(3).toInt();
        if (seconds < 0) seconds = 0;
        if (seconds > 600) seconds = 600;
        watchdogMs = (unsigned long)seconds * 1000UL;
        Serial.print("WDT;");
        Serial.println(seconds);
    }
    // ── Barrera ──
    else if (HAS_BARRIER && cmd == "OPEN") {
        barrierServo.write(ANGLE_OPEN);
        currentBarrierStatus = "OPEN";
    }
    else if (HAS_BARRIER && cmd == "CLOSE") {
        barrierServo.write(ANGLE_CLOSE);
        currentBarrierStatus = "CLOSE";
    }
    else if (HAS_BARRIER && cmd == "STATUS") {
        Serial.println(currentBarrierStatus);
    }
    // ── Semáforo ──
    else if (HAS_LIGHT && cmd == "RED") {
        setRed();
    }
    else if (HAS_LIGHT && cmd == "GRN") {
        digitalWrite(PIN_RED, HIGH);     // rojo OFF
        digitalWrite(PIN_GREEN, LOW);    // verde ON (LOW activa relay)
        currentColor = "GRN";
    }
    else if (HAS_LIGHT && (cmd == "OFF" || cmd == "YEL")) {
        digitalWrite(PIN_RED, HIGH);     // rojo OFF
        digitalWrite(PIN_GREEN, HIGH);   // verde OFF
        currentColor = "OFF";
    }
    else if (HAS_LIGHT && cmd == "COLOR") {
        Serial.println(currentColor);
    }
}
