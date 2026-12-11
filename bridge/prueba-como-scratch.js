// Con el puente abierto: node bridge/prueba-como-scratch.js [--simular]
const assert = require('node:assert/strict');

const modoSimulado = process.argv.includes('--simular');
const url = 'ws://127.0.0.1:20111/scratch/ble';
const servicio = 61445;
const rx = '5261da01-fa7e-42ab-850b-7c80220097cc';
const tx = '5261da02-fa7e-42ab-850b-7c80220097cc';
const huecoLimite = 2000;
const duracion = 32000;
const espera = ms => new Promise(resolve => setTimeout(resolve, ms));
const pendiente = new Map();
const ws = new WebSocket(url);
let id = 0;
let anunciada;
let inicio, ultima, maxHueco = 0, paquetes = 0;
let textos = 0, matrices = 0, terminada = false;
const inclinaciones = new Set(), botonA = new Set();

function fallo(error) {
  console.error('FALLO:', error);
  process.exit(1);
}

function pedir(method, params) {
  return new Promise(resolve => {
    const actual = id++;
    const plazo = setTimeout(() => fallo('sin respuesta a ' + method + ' id=' + actual), 3000);
    pendiente.set(actual, { resolve, plazo });
    ws.send(JSON.stringify({ jsonrpc: '2.0', method, params, id: actual }));
  });
}

function recibirMuestra(mensaje) {
  if (inicio === undefined) return;
  const ahora = performance.now();
  const hueco = ahora - (ultima ?? inicio);
  if (hueco > huecoLimite) fallo('hueco entre notificaciones de ' + hueco.toFixed(0) + ' ms');
  ultima = ahora;
  maxHueco = Math.max(maxHueco, hueco);
  const bytes = Buffer.from(mensaje, 'base64');
  assert.equal(bytes.length, 10);
  inclinaciones.add(bytes.readInt16BE(0));
  botonA.add(bytes[4]);
  paquetes++;
}

ws.onmessage = ({ data }) => {
  try {
    const m = JSON.parse(data);
    if (Object.hasOwn(m, 'error')) fallo(JSON.stringify(m));
    if (m.method === 'didDiscoverPeripheral') anunciada ??= m.params;
    if (m.method === 'characteristicDidChange') recibirMuestra(m.params.message);
    if (pendiente.has(m.id)) {
      const peticion = pendiente.get(m.id);
      clearTimeout(peticion.plazo);
      pendiente.delete(m.id);
      peticion.resolve(m.result);
    }
  } catch (error) {
    fallo(error);
  }
};

ws.onerror = () => fallo('error del WebSocket');
ws.onclose = ({ code }) => {
  if (!terminada || code !== 1000) fallo('cierre inesperado con código ' + code);
  clearTimeout(plazoTotal);
};
const plazoTotal = setTimeout(() => fallo('plazo total de la prueba agotado'), 48000);

ws.onopen = async () => {
  let vigia;
  try {
    await pedir('discover', { filters: [{ services: [servicio] }] });
    while (!anunciada) await espera(25);
    console.log('Descubierta:', anunciada.name);
    if (modoSimulado) assert.equal(anunciada.name, 'micro:bit simulada');
    await pedir('connect', { peripheralId: anunciada.peripheralId });
    console.log('Conectada.');
    inicio = performance.now();
    const lectura = await pedir('read', { serviceId: servicio, characteristicId: rx, startNotifications: true });
    assert.equal(Buffer.from(lectura.message, 'base64').length, 10);
    await pedir('startNotifications', { serviceId: servicio, characteristicId: rx });
    vigia = setInterval(() => {
      if (performance.now() - (ultima ?? inicio) > huecoLimite) fallo('más de 2000 ms sin notificaciones');
    }, 25);

    async function escribir(bytes) {
      const resultado = await pedir('write', {
        serviceId: servicio, characteristicId: tx, message: bytes.toString('base64'),
        encoding: 'base64', withResponse: true,
      });
      assert.equal(resultado, bytes.length);
    }

    if (modoSimulado) {
      const invalida = await pedir('write', { message: '***' });
      assert.equal(invalida, 0);
      console.log('Escritura inválida: respuesta de éxito y conexión activa.');
    }
    const texto = Buffer.from([0x81, ...Buffer.from('PRUEBA-LED-SIN-LOG')]);
    const matriz = Buffer.from([0x82, 0b01010, 0b01010, 0, 0b10001, 0b01110]);
    while (performance.now() - inicio < duracion) {
      await escribir(texto);
      textos++;
      await espera(250);
      await escribir(matriz);
      matrices++;
      await espera(250);
    }

    assert(paquetes > 0);
    assert(performance.now() - ultima <= huecoLimite);
    if (modoSimulado) {
      assert(inclinaciones.size > 1);
      assert(botonA.has(0) && botonA.has(1));
    }
    console.log('OK ' + ((performance.now() - inicio) / 1000).toFixed(2) + ' s; ' +
      textos + ' escrituras de texto, ' + matrices + ' de matriz; 0 respuestas con error.');
    console.log('OK ' + paquetes + ' notificaciones; mayor hueco ' + maxHueco.toFixed(0) +
      ' ms; ' + inclinaciones.size + ' inclinaciones distintas; botón A ' + [...botonA].sort().join('/'));
    terminada = true;
    ws.close(1000);
  } catch (error) {
    fallo(error);
  } finally {
    clearInterval(vigia);
  }
};
