const path = require('node:path');

try {
  const [binary, addon] = process.argv.slice(2);
  if (!path.isAbsolute(binary) || !path.isAbsolute(addon)) throw new Error('Caminho inválido');
  process.exitCode = require(addon).run(binary);
} catch (error) {
  console.error(`Falha ao hospedar o backend .NET (${error.name}).`);
  process.exitCode = 1;
}
