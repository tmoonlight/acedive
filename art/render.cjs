// Development only. The build uses the checked-in PNG and multi-size ICO.
const fs = require("node:fs");
const path = require("node:path");
const sharp = require("sharp");
process.chdir(__dirname);
(async () => {
  const raster = n => sharp("ACEDive.svg", {density: 288}).resize(n,n).png().toBuffer();
  fs.writeFileSync("ACEDive.png", await raster(512));
  const sizes = [16,20,24,32,40,48,64,128,256];
  const header = Buffer.alloc(6 + 16 * sizes.length);
  header.writeUInt16LE(1,2);
  header.writeUInt16LE(sizes.length,4);
  const chunks = [header];
  let offset = header.length;
  for(const [index, size] of sizes.entries()){
    const bytes = await raster(size);
    const entry = 6+index*16;
    header[entry] = header[entry+1] = size % 256;
    header.writeUInt16LE(1,entry+4);
    header.writeUInt16LE(32,entry+6);
    header.writeUInt32LE(bytes.length,entry+8);
    header.writeUInt32LE(offset,entry+12);
    chunks.push(bytes);
    offset+=bytes.length;
  }
  fs.writeFileSync(path.join(__dirname,"ACEDive.ico"),Buffer.concat(chunks));
})();
