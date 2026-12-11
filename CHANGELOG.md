# Cambios

## v1.2 (11-12-2026) — primera versión publicada en GitHub
- Registro de diagnóstico `ScratchCable-log.txt` (junto al .exe o en %TEMP%): sistema, navegador u origen, peticiones de Scratch, resumen cada 2 s (datos por segundo, mayor hueco, envíos lentos), lo que imprime la placa y el motivo de cada corte. Tope de 20 MB.

## v1.1 (11-12-2026, no publicada)
- El puente manda a Scratch solo el dato más reciente, como mucho cada 50 ms, solo al cambiar y con un latido de 1 s (antes reenviaba cada línea serie, unas 25 por segundo).
- El firmware redondea la inclinación a grados enteros con margen de 1,2° y protege el bucle con try/except.
- Motivo: en los PCs del instituto iba con retraso y se desconectaba. Causa sin confirmar.

## v1.0 (11-12-2026, no publicada)
- Primera versión: puente que se hace pasar por Scratch Link y firmware MicroPython que manda los sensores por el cable USB. Probada en un portátil con Scratch Desktop 3.32.1 y una micro:bit V2.
