# Cambios

## v1.3.2 (sin publicar)
- Al volver a conectar la placa ya no falla la copia de `DETAILS.TXT` («Acceso denegado»): en la placa es de solo lectura y la copia heredaba el atributo.

## v1.3.1 (15-12-2026)
- Todo se registra solo dentro de la carpeta del programa, en `registros` (registro, `sistema.txt` y el `DETAILS.TXT` de cada micro:bit, que se copian al arrancar y al conectar). Basta con copiar la carpeta de ScratchCable para llevarse el diagnóstico. Si no se puede escribir ahí, va a Documentos\ScratchCable y si no a %TEMP%.
- El ZIP de la tecla D se guarda también en `registros`, no en el Escritorio.

## v1.3 (11-12-2026)
- Una escritura fallida ya no corta Scratch. Hasta cuatro órdenes esperan en cola y, si llegan más, se descarta la más antigua.
- Si la placa falla o pasan 3 segundos sin datos válidos, el puente intenta reabrir el mismo COM y deja tiempo para que arranque la placa. Durante unos 30 segundos sigue enviando la última muestra o ceros si aún no llegó ninguna. Si no llega la primera muestra en 3 segundos, la consola indica qué archivo grabar. Si la placa sigue sin responder, el registro explica el corte.
- Las conexiones de Scratch tienen plazos de negociación y envío. El registro distingue el cierre de Scratch, el fin de TCP, un envío bloqueado y un fallo definitivo de la placa.
- Se desactiva la edición rápida de la ventana negra. La consola y el archivo se escriben en segundo plano. El registro de Documentos incluye los tiempos y resultados de las órdenes de pantalla sin guardar el texto.
- Pulsa D para crear en el Escritorio un ZIP con el registro y los datos de diagnóstico. Abre `ScratchCable-simulado.cmd` para probar Scratch sin placa.
- El firmware consulta más a menudo el puerto USB para que las órdenes tengan menos tiempo para acumularse.

## v1.2 (11-12-2026) — primera versión publicada en GitHub
- Registro de diagnóstico `ScratchCable-log.txt` (junto al .exe o en %TEMP%): sistema, navegador u origen, peticiones de Scratch, resumen cada 2 s (datos por segundo, mayor hueco, envíos lentos), lo que imprime la placa y el motivo de cada corte. Tope de 20 MB.

## v1.1 (11-12-2026, no publicada)
- El puente manda a Scratch solo el dato más reciente, como mucho cada 50 ms, solo al cambiar y con un latido de 1 s (antes reenviaba cada línea serie, unas 25 por segundo).
- El firmware redondea la inclinación a grados enteros con margen de 1,2° y protege el bucle con try/except.
- Motivo: en los PCs del instituto iba con retraso y se desconectaba. Causa sin confirmar.

## v1.0 (11-12-2026, no publicada)
- Primera versión: puente que se hace pasar por Scratch Link y firmware MicroPython que manda los sensores por el cable USB. Probada en un portátil con Scratch Desktop 3.32.1 y una micro:bit V2.
