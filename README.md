# Scratch + micro:bit por cable USB

Permite usar la extensión **micro:bit** de Scratch **sin Bluetooth**, conectando la placa con el cable USB. Está pensado para los ordenadores del instituto: **no se instala nada y no pide permisos de administrador**.

> Esta parte de arriba es para quien lo va a usar en clase. La parte técnica empieza en [Cómo funciona](#cómo-funciona).

## 1. Descargar

1. Entra en **[la última versión](../../releases/latest)** y, en el apartado *Assets*, pulsa **`ScratchCable-microbit.zip`** para descargarlo.
2. Ve a la carpeta Descargas, haz **clic derecho** sobre el zip y pulsa **Extraer todo** → **Extraer**.
   No abras los ficheros desde dentro del zip sin extraer: el programa funcionaría, pero no podría guardar su registro donde toca.
3. Sale una carpeta llamada **`ScratchCable`**. Esa carpeta es todo el programa: se puede copiar a un pendrive o a otro ordenador.

Dentro hay:

| Fichero | Para qué sirve |
|---|---|
| `ScratchCable.exe` | El programa del ordenador. Se abre antes de Scratch. |
| `scratch-cable-microbit.hex` | El programa que va **dentro** de la micro:bit (se graba una sola vez por placa). |
| `scratch-cable-microbit-V2.hex` | Lo mismo, solo para micro:bit V2, por si el anterior diera error (`FAIL.TXT`). |
| `ScratchCable-simulado.cmd` | Para probar Scratch **sin placa** (ver el punto 4). |
| `LEEME.txt` | Estas mismas instrucciones, resumidas. |

## 2. Preparar la micro:bit (una sola vez por placa)

1. Conecta la micro:bit por USB. Aparece una unidad llamada **MICROBIT**, como si fuera un pendrive.
2. Arrastra **`scratch-cable-microbit.hex`** a esa unidad.
3. La luz de atrás parpadea unos segundos y, al acabar, la pantalla de la placa muestra un ✔.

Si la placa tenía el programa oficial de Scratch para Bluetooth, este lo sustituye. Para volver al Bluetooth, basta con grabar otra vez el hex oficial.

## 3. Usarlo en clase

1. Conecta la micro:bit por USB.
2. Abre **`ScratchCable.exe`** (doble clic). Sale una ventana negra: **déjala abierta** (se puede minimizar, no hace falta tocar nada en ella).
   - La primera vez en un ordenador puede tardar unos segundos en aparecer, porque el antivirus lo revisa. Espera y no lo abras dos veces.
   - Si sale el aviso azul «Windows protegió su PC», pulsa **Más información → Ejecutar de todas formas**.
3. Abre **Scratch** (el de escritorio), añade la extensión **micro:bit** y pulsa **Conectar**.
4. Aparece «**micro:bit por cable (COMx)**»: pulsa **Conectar**. Ya se puede usar como siempre.
5. Al terminar, cierra Scratch y la ventana negra.

**Problemas frecuentes**

- *«El puerto 20111 ya está en uso»*: está abierto Scratch Link (el del Bluetooth) u otro ScratchCable. Ciérralo (icono junto al reloj → Salir) y vuelve a abrir ScratchCable.
- *La ventana dice que la micro:bit no manda datos*: la placa no tiene el programa. Repite el punto 2.
- *No aparece ninguna micro:bit*: prueba otro cable (algunos solo cargan y no pasan datos) u otro puerto USB.
- Solo un programa puede usar la placa a la vez: cierra MakeCode u otras ventanas de Scratch.

## 4. Probar sin placa

Sirve para saber si un problema viene del ordenador o de la placa.

1. Cierra `ScratchCable.exe` si está abierto.
2. Abre **`ScratchCable-simulado.cmd`**.
3. En Scratch, conecta la extensión micro:bit a «**micro:bit simulada**». Scratch recibe una inclinación que va cambiando y pulsaciones del botón A.

Si se corta igual sin placa, el problema está en el ordenador o en Scratch. Si solo pasa con la placa, mira el cable, el puerto USB o la micro:bit.

## 5. Si algo falla: qué mandar

**No hay que hacer nada especial.** Desde que se abre hasta que se cierra, ScratchCable guarda solo lo que pasa en la carpeta **`registros`**, dentro de la carpeta `ScratchCable`:

| Fichero en `registros` | Qué es |
|---|---|
| `ScratchCable-log.txt` | El registro: cada conexión, cada corte y su motivo. **Es el importante.** |
| `sistema.txt` | Versión de Windows y del programa, y el puerto de la micro:bit. |
| `MICROBIT-X-DETAILS.TXT` | La ficha de la micro:bit que estaba conectada. |

Si la carpeta no deja escribir, la ventana negra indica en la línea «Registro» dónde lo ha guardado.

Opcional: en la ventana negra (vuelve a ella con **Alt+Tab**) la tecla **D** crea un zip con todo eso dentro de `registros`.

### Cómo avisar con una «issue» de GitHub

Hace falta una cuenta de GitHub (es gratis). Si no tienes, basta con pasarle la carpeta `registros` (o la carpeta `ScratchCable` entera) al autor por correo o en un pendrive.

1. **Cierra la ventana negra** primero, para que el registro quede completo.
2. Entra en **[Issues → New issue](../../issues/new/choose)** y elige **«Informe de prueba»**.
3. **Título:** dónde y con qué versión, por ejemplo `Prueba en INFO3, PC 12, v1.3.2`.
4. Contesta las preguntas de la plantilla: qué Scratch (escritorio o web), qué pasó (se desconecta, va con retraso, no encuentra la placa…) y cuánto tardó en fallar.
5. **Arrastra al cuadro de texto** los ficheros de la carpeta `registros`: `ScratchCable-log.txt`, `sistema.txt` y `MICROBIT-…-DETAILS.TXT` (o el zip de la tecla D). Espera a que terminen de subirse.
6. Pulsa **Submit new issue**.

Aunque todo vaya bien, el informe también sirve: así se sabe en qué ordenadores funciona.

> El repositorio es público: los ficheros que subas los puede ver cualquiera. El registro no guarda textos de los alumnos, pero sí la ruta de la carpeta, que incluye el nombre de usuario de Windows. Si no quieres que se vea, mándalo por correo en vez de subirlo.

## Cómo funciona

La extensión oficial de micro:bit solo habla con **Scratch Link** por `ws://127.0.0.1:20111/scratch/ble`, con JSON-RPC.
Lo comprobé en el código de Scratch Desktop 3.32.1, en `app.asar` → `dist/renderer/757.bundle.js`.

- `dist/ScratchCable.exe` (`bridge/ScratchCable.cs`) escucha en ese puerto, solo en `127.0.0.1`, y se hace pasar por Scratch Link. Responde a `discover` con las micro:bit conectadas por USB (VID `0D28` / PID `0204`, buscadas por WMI), a `connect` abre su puerto COM, y traduce `read`/`write` y las notificaciones `characteristicDidChange`.
- `dist/scratch-cable-microbit.hex` es un hex universal (V1 y V2) con MicroPython oficial (v1.1.1 y v2.1.1) más [`firmware/main.py`](firmware/main.py). Manda por serie los mismos 10 bytes que el firmware oficial y obedece los comandos `0x81` (texto) y `0x82` (matriz de LEDs). Todo viaja como texto en hexadecimal.
- El `.exe` es C# 5 compilado con el `csc.exe` de .NET Framework 4, incluido en Windows 10 y 11. El ZIP de diagnóstico usa las bibliotecas de compresión de .NET Framework 4.5 en adelante. El puente se ejecuta sin instalación ni permisos de administrador.

| Dato que lee Scratch | Byte | Origen en la micro:bit |
|---|---|---|
| tiltX, tiltY (décimas de grado, int16 BE) | 0–3 | `atan2` del acelerómetro (`SIGNO_X`/`SIGNO_Y` en `main.py`) |
| botón A, B | 4–5 | `button_a/b.is_pressed()` |
| pines 0, 1, 2 | 6–8 | `pinN.is_touched()` |
| gestos (1 agitar, 2 saltar, 4 mover) | 9 | `was_gesture('shake'/'freefall')` y cambio brusco de la aceleración; cada gesto se mantiene 400 ms |

## Compilar

```powershell
bridge\build.cmd                        # desde la raíz -> dist/ScratchCable.exe
Push-Location firmware
npm ci                                  # solo si faltan las dependencias de compilación
node build-hex.js                       # -> dist/scratch-cable-microbit*.hex
Pop-Location
```

Con `dist/ScratchCable-simulado.cmd` abierto, ejecuta desde la raíz:

```powershell
node bridge/prueba-como-scratch.js --simular
node bridge/prueba-red.js
```

También puedes ejecutar la primera prueba sin `--simular` con el puente normal y una placa. `dist/ScratchCable.exe --diagnostico` crea el ZIP a partir del registro existente sin abrir otro puente.

## Estado

- 11-12-2026, v1.0: probado en el Zenbook con una micro:bit V2 y un cliente que hace las mismas llamadas que Scratch: descubre la placa, se conecta, recibe unos 22 paquetes por segundo, y el texto y la matriz llegan a la placa.
- 11-12-2026: probado también en Scratch Desktop 3.32.1 real: conecta («micro:bit por cable (COM7)»), no se cae y los bloques leen los sensores.
- 11-12-2026, v1.1: solo se manda a Scratch el dato más reciente, al cambiar (como mucho cada 50 ms) y con un latido de 1 s; la inclinación va en grados enteros con margen. Es por el retraso y los cortes en el insti; la causa aún no está confirmada.
- 11-12-2026, v1.2: registro de diagnóstico en `ScratchCable-log.txt` (junto al .exe o en %TEMP%), con sistema, navegador u origen, peticiones de Scratch, resumen cada 2 s (datos por segundo, mayor hueco, envíos lentos), lo que imprime la placa y el motivo de cada corte. Tope de 20 MB.
- 11-12-2026, v1.3: el puente conserva la última muestra durante un corte USB breve, reintenta el mismo COM durante unos 30 s y mantiene la conexión de Scratch ante fallos de escritura. Hasta la primera muestra de una conexión nueva envía ceros. Una orden de pantalla puede perderse durante el corte o si se llena la cola.
- 15-12-2026, v1.3.1: todo el diagnóstico se guarda solo en la carpeta `registros` del programa.
- 16-12-2026: probada la v1.3.1 en el PC de la profesora (Windows 11 Education, Scratch Desktop 3.29.1, micro:bit V2): sin cortes, 22 datos por segundo, huecos de unos 50 ms. v1.3.2 arregla la copia repetida de `DETAILS.TXT`.
- Sin probar todavía: una sesión larga en un PC de alumno; los signos de la inclinación (delante/atrás, izquierda/derecha); los umbrales de los gestos; las micro:bit V1.
