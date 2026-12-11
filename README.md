# Scratch + micro:bit por cable USB

Permite usar la extensión **micro:bit** de Scratch sin Bluetooth, en PCs donde no se puede instalar nada ni hay permisos de administrador.

## Descargar y usar

1. Ve a **[Releases](../../releases/latest)** y descarga `ScratchCable-microbit.zip`.
2. Haz clic derecho en el zip → **Extraer todo** (no lo abras con doble clic sin extraer).
3. Sigue [`dist/LEEME.txt`](dist/LEEME.txt): grabar el `.hex` en la micro:bit una vez y abrir `ScratchCable.exe` antes de Scratch.

## Si falla, pulsa D

Cambia a la ventana negra de ScratchCable con **Alt+Tab** y pulsa **D**. Envía a quien te ayude el archivo **ScratchCable-diagnostico-AAAAMMDD-HHMMSS.zip** que aparece en el Escritorio. Dentro van el registro, la versión de Windows y de ScratchCable, la ruta del programa, los puertos de micro:bit detectados y el `DETAILS.TXT` de cada unidad MICROBIT conectada.

El registro habitual está en **Documentos → ScratchCable → ScratchCable-log.txt**. Si Windows impide escribir ahí, la ventana indica la ruta usada junto al ejecutable o en `%TEMP%`. Durante la clase basta con dejar la ventana abierta o minimizarla. No hace falta pinchar dentro.

## Probar sin placa

1. Cierra la copia normal de ScratchCable si está abierta.
2. En la carpeta que salió de **Extraer todo**, abre **ScratchCable-simulado.cmd**.
3. En Scratch, conecta la extensión micro:bit a **micro:bit simulada** y prueba el proyecto. Scratch recibe inclinación variable y pulsaciones del botón A. Las órdenes de pantalla quedan registradas.
4. Si el mismo corte ocurre sin placa, prueba el PC o Scratch. Si ocurre solo con la placa, comprueba el cable, el puerto USB y la micro:bit.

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
- v1.3: el puente conserva la última muestra durante un corte USB breve, reintenta el mismo COM durante unos 30 s y mantiene la conexión de Scratch ante fallos de escritura. Hasta la primera muestra de una conexión nueva envía ceros. Una orden de pantalla puede perderse durante el corte o si se llena la cola.
- Sin probar todavía: los signos de la inclinación (delante/atrás, izquierda/derecha); los umbrales de los gestos; las micro:bit V1; los PCs del insti (AppLocker, SmartScreen).
