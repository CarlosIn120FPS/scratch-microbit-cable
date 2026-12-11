# Scratch micro:bit por cable USB (sin Bluetooth).
# Hace lo mismo que el firmware oficial de Scratch (scratch-microbit-1.2.0.hex),
# pero habla por el puerto serie USB con ScratchCable.exe en vez de por Bluetooth.
#
# Protocolo (texto, una linea por mensaje, 115200 baudios):
#   micro:bit -> PC:  "S" + 20 cifras hex + "\n"  = los 10 bytes que Scratch espera:
#                     tiltX(int16 BE) tiltY(int16 BE) botonA botonB pin0 pin1 pin2 gestos
#                     (inclinacion en decimas de grado; gestos: 1=agitar 2=saltar 4=mover)
#   PC -> micro:bit:  "W" + bytes en hex + "\n"  = lo que Scratch escribe:
#                     0x81 + texto  -> mostrar texto
#                     0x82 + 5 bytes -> matriz de LEDs (un byte por fila, bit n = columna n)
# Todo va en texto (nunca bytes crudos) para que un 0x03 no corte el programa (Ctrl-C).

from microbit import *
import math

try:
    import micropython
    micropython.kbd_intr(-1)
except Exception:
    pass

uart.init(115200)

RAD = 57.29578        # grados por radian
HOLD = 400            # ms que se mantiene activo un gesto
MOVE_UMBRAL = 350     # cambio de aceleracion (mg) que cuenta como "movido"
PERIODO = 40          # ms entre envios (25 por segundo)
SONDEO_UART = 5       # ms entre lecturas para vaciar el pequeno bufer RX
# Signos para que derecha/izquierda/delante/atras coincidan con el firmware oficial
SIGNO_X = 1
SIGNO_Y = 1

shake_t = -10000
jump_t = -10000
move_t = -10000
ultimo = None
buf = b''
rep_x = 0
rep_y = 0


def h16(v):
    return '%04x' % (v & 0xFFFF)


def ejecutar(linea):
    if len(linea) < 3 or linea[0] != 87:  # 'W'
        return
    datos = []
    for i in range(1, len(linea) - 1, 2):
        try:
            datos.append(int(linea[i:i + 2], 16))
        except ValueError:
            return
    if not datos:
        return
    cmd = datos[0]
    if cmd == 0x81:
        texto = ''.join(chr(b) if 32 <= b < 127 else '?' for b in datos[1:])
        if texto:
            display.scroll(texto, wait=False)
    elif cmd == 0x82 and len(datos) >= 6:
        filas = []
        for r in range(5):
            fila = datos[1 + r]
            filas.append(''.join('9' if (fila >> c) & 1 else '0' for c in range(5)))
        display.show(Image(':'.join(filas)))


display.show(Image.YES)
sleep(600)
display.clear()


def muestrear():
    global shake_t, jump_t, move_t, ultimo, rep_x, rep_y
    ahora = running_time()

    if accelerometer.was_gesture('shake'):
        shake_t = ahora
    if accelerometer.was_gesture('freefall'):
        jump_t = ahora

    x, y, z = accelerometer.get_values()
    if ultimo is not None:
        if abs(x - ultimo[0]) + abs(y - ultimo[1]) + abs(z - ultimo[2]) > MOVE_UMBRAL:
            move_t = ahora
    ultimo = (x, y, z)

    # Grados enteros con margen de 1 grado: quieta no "tiembla", asi solo se manda al cambiar
    ax = SIGNO_X * math.atan2(x, math.sqrt(y * y + z * z)) * RAD
    ay = SIGNO_Y * math.atan2(y, math.sqrt(x * x + z * z)) * RAD
    if abs(ax - rep_x) >= 1.2:
        rep_x = int(round(ax))
    if abs(ay - rep_y) >= 1.2:
        rep_y = int(round(ay))
    tx = rep_x * 10
    ty = rep_y * 10

    g = 0
    if ahora - shake_t < HOLD:
        g |= 1
    if ahora - jump_t < HOLD:
        g |= 2
    if ahora - move_t < HOLD:
        g |= 4

    uart.write('S' + h16(tx) + h16(ty) + '%02x%02x%02x%02x%02x%02x\n' % (
        button_a.is_pressed(), button_b.is_pressed(),
        pin0.is_touched(), pin1.is_touched(), pin2.is_touched(), g))


def leer_ordenes():
    global buf
    datos = uart.read()
    if datos:
        buf += datos
        while b'\n' in buf:
            linea, buf = buf.split(b'\n', 1)
            ejecutar(linea.strip() + b'\n')
        if len(buf) > 200:
            buf = b''


ultima_muestra = -PERIODO
while True:
    ahora = running_time()
    if ahora < ultima_muestra or ahora - ultima_muestra >= PERIODO:
        ultima_muestra = ahora
        try:
            muestrear()
        except Exception:
            pass  # un fallo de sensores no impide leer las ordenes

    try:
        leer_ordenes()
    except Exception:
        buf = b''  # un fallo de pantalla/UART no impide muestrear
    sleep(SONDEO_UART)
