// Con ScratchCable.exe --simular abierto: node bridge/prueba-red.js
const assert = require('node:assert/strict');
const net = require('node:net');
const { once } = require('node:events');

const puerto = 20111;
const host = '127.0.0.1';
const espera = ms => new Promise(resolve => setTimeout(resolve, ms));
const plazo = setTimeout(() => { console.error('FALLO: plazo de prueba de red agotado'); process.exit(1); }, 20000);

function cabecera(ruta, agente) {
  return 'GET ' + ruta + ' HTTP/1.1\r\nHost: ' + host + ':' + puerto + '\r\n' +
    'Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n' +
    'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nUser-Agent: ' + agente + '\r\n\r\n';
}

async function respuestaHttp(peticion) {
  const socket = net.createConnection(puerto, host);
  const partes = [];
  socket.on('data', datos => partes.push(datos));
  await once(socket, 'connect');
  socket.write(peticion);
  await once(socket, 'close');
  return Buffer.concat(partes).toString('ascii');
}

function recibirDatos(etapa) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket('ws://' + host + ':' + puerto + '/scratch/ble');
    let fase = 'discover';
    let id = 0, terminada = false;
    const pedir = (method, params) => ws.send(JSON.stringify({ jsonrpc: '2.0', method, params, id: ++id }));
    ws.onopen = () => pedir('discover', { filters: [{ services: [61445] }] });
    ws.onerror = () => reject(new Error('WebSocket falló en ' + etapa));
    ws.onclose = ({ code }) => {
      if (!terminada || code !== 1000) reject(new Error('WebSocket cerró en ' + etapa + ' con código ' + code));
      else resolve();
    };
    ws.onmessage = ({ data }) => {
      try {
        const m = JSON.parse(data);
        assert(!Object.hasOwn(m, 'error'), JSON.stringify(m));
        if (m.method === 'didDiscoverPeripheral' && fase === 'discover') {
          assert.equal(m.params.name, 'micro:bit simulada');
          fase = 'connect';
          pedir('connect', { peripheralId: m.params.peripheralId });
        } else if (fase === 'connect' && m.id === id) {
          fase = 'datos';
          pedir('read', { startNotifications: true });
        } else if (fase === 'datos' && m.method === 'characteristicDidChange') {
          assert.equal(Buffer.from(m.params.message, 'base64').length, 10);
          console.log('OK cliente nuevo recibió datos ' + etapa + '.');
          terminada = true;
          fase = 'fin';
          ws.close(1000);
        }
      } catch (e) {
        reject(e);
      }
    };
  });
}

async function probar() {
  const respuesta = await respuestaHttp(cabecera('/scratch/bt', 'ScratchCable-prueba-bt'));
  assert.match(respuesta, /^HTTP\/1\.1 404 /);
  console.log('OK /scratch/bt respondió HTTP 404.');

  const antes = performance.now();
  const parcial = await respuestaHttp('GET /scratch/ble HTTP/1.1\r\n');
  const ms = performance.now() - antes;
  assert.equal(parcial, '');
  assert(ms >= 2500 && ms < 5000, 'cierre de negociación tras ' + ms.toFixed(0) + ' ms');
  console.log('OK negociación incompleta cerrada tras ' + ms.toFixed(0) + ' ms.');

  const mudo = net.createConnection(puerto, host);
  mudo.pause(); // Nunca leer, ni siquiera la respuesta HTTP.
  try {
    await once(mudo, 'connect');
    mudo.on('error', () => { /* El puente puede cerrar antes de terminar el envío de prueba. */ });
    mudo.write(cabecera('/scratch/ble', 'ScratchCable-prueba-sin-lectura'));

    // Los pings son tramas normales. Sus pongs llenan la salida aunque no haya una placa conectada.
    const tam = 131;
    const pings = Buffer.alloc(tam * 8192);
    for (let i = 0; i < pings.length; i += tam) {
      pings[i] = 0x89;
      pings[i + 1] = 0x80 | 125;
      pings.writeUInt32BE(i + 1, i + 2);
    }
    for (let i = 0; i < 8; i++) mudo.write(pings);
    console.log('Cliente sin lectura abierto, pings encolados para llenar la salida TCP.');
    await espera(3500);
    await recibirDatos('mientras el cliente sin lectura seguía pausado');
  } finally {
    mudo.destroy();
  }
  await recibirDatos('tras desconectar al cliente sin lectura');
}

probar().then(() => clearTimeout(plazo)).catch(error => {
  console.error('FALLO:', error);
  process.exit(1);
});
