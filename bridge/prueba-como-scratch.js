// Prueba del puente: hace las mismas llamadas JSON-RPC que la extension micro:bit de Scratch.
// Uso: con ScratchCable.exe abierto y la micro:bit conectada -> node prueba-como-scratch.js
let id = 0;
const pend = {};
const ws = new WebSocket('ws://127.0.0.1:20111/scratch/ble');
const req = (method, params) => new Promise((res, rej) => {
  const i = id++; pend[i] = { res, rej };
  ws.send(JSON.stringify({ jsonrpc: '2.0', method, params, id: i }));
});
let paquetes = 0, ultimo = null;
ws.onmessage = async (ev) => {
  const m = JSON.parse(ev.data);
  if (m.method === 'didDiscoverPeripheral') {
    console.log('descubierta:', m.params);
    await req('connect', { peripheralId: m.params.peripheralId });
    console.log('conectada');
    await req('read', { serviceId: 61445, characteristicId: '5261da01-fa7e-42ab-850b-7c80220097cc', startNotifications: true });
    const txt = Buffer.from([0x81, ...Buffer.from('OK')]).toString('base64');
    console.log('write texto ->', await req('write', { serviceId: 61445, characteristicId: '5261da02-fa7e-42ab-850b-7c80220097cc', message: txt, encoding: 'base64', withResponse: true }));
    setTimeout(async () => {
      const cara = Buffer.from([0x82, 0b01010, 0b01010, 0, 0b10001, 0b01110]).toString('base64');
      console.log('write matriz ->', await req('write', { serviceId: 61445, characteristicId: '5261da02-fa7e-42ab-850b-7c80220097cc', message: cara, encoding: 'base64', withResponse: true }));
    }, 2500);
    setTimeout(() => {
      const t = Buffer.from(ultimo, 'base64');
      let tx = (t[0] << 8) | t[1]; if (tx > 32768) tx -= 65536;
      let ty = (t[2] << 8) | t[3]; if (ty > 32768) ty -= 65536;
      console.log(`paquetes en 4 s: ${paquetes}; tiltX=${tx / 10} tiltY=${ty / 10} A=${t[4]} B=${t[5]} gestos=${t[9]}`);
      ws.close(); process.exit(0);
    }, 4000);
  } else if (m.method === 'characteristicDidChange') {
    paquetes++; ultimo = m.params.message;
  } else if ('id' in m && pend[m.id]) {
    m.error ? pend[m.id].rej(m.error) : pend[m.id].res(m.result); delete pend[m.id];
  }
};
ws.onopen = async () => { console.log('socket abierto'); console.log('discover ->', await req('discover', { filters: [{ services: [61445] }] })); };
ws.onerror = (e) => { console.log('error socket', e.message); process.exit(1); };
setTimeout(() => { console.log('TIMEOUT'); process.exit(2); }, 15000);
