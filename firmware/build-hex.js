// Genera dist/scratch-cable-microbit.hex: un hex universal (micro:bit V1 y V2)
// con MicroPython oficial + main.py. Uso: node build-hex.js
const fs = require('fs');
const path = require('path');
const { MicropythonFsHex } = require('@microbit/microbit-fs');

const dir = __dirname;
const v1 = fs.readFileSync(path.join(dir, 'vendor', 'micropython-microbit-v1.1.1.hex'), 'utf8');
const v2 = fs.readFileSync(path.join(dir, 'vendor', 'micropython-microbit-v2.1.1.hex'), 'utf8');
const code = fs.readFileSync(path.join(dir, 'main.py'), 'utf8');

const mpfs = new MicropythonFsHex([
  { hex: v1, boardId: 0x9900 },
  { hex: v2, boardId: 0x9903 },
]);
mpfs.write('main.py', code);

const dist = path.join(dir, '..', 'dist');
const salidas = {
  // Universal: vale para V1 y V2 (en V1 necesita DAPLink 0249 o posterior)
  'scratch-cable-microbit.hex': mpfs.getUniversalHex(),
  'scratch-cable-microbit-V2.hex': mpfs.getIntelHex(0x9903),
};
for (const [nombre, hex] of Object.entries(salidas)) {
  const out = path.join(dist, nombre);
  fs.writeFileSync(out, hex);
  console.log('Escrito', out, fs.statSync(out).size, 'bytes');
}
