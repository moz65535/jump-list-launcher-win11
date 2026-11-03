'use strict';
// Offline SVG rasterization only; no browser, network, or package installation.
const fs = require('fs');
const path = require('path');
const sharp = require(path.join(process.argv[2], 'sharp'));
async function main() {
  const jobs = JSON.parse(fs.readFileSync(0, 'utf8'));
  for (const job of jobs) {
    if (fs.existsSync(job.output)) throw new Error('Refusing to overwrite: ' + job.output);
    let svg = fs.readFileSync(job.input, 'utf8');
    const previous = /-prev(?:-|\.)/.test(path.basename(job.input));
    const mirror = ' transform="translate(64 0) scale(-1 1)"';
    if (previous) {
      if (svg.split(mirror).length !== 2) throw new Error('Unexpected mirror transform');
      svg = svg.replace(mirror, '');
    }
    const high = await sharp(Buffer.from(svg), { density: 72 * job.size * 4 / 64 })
      .resize(job.size * 4, job.size * 4).ensureAlpha().png().toBuffer();
    const small = await sharp(high).resize(job.size, job.size, { kernel: sharp.kernel.lanczos3 })
      .ensureAlpha().png({ compressionLevel: 9, adaptiveFiltering: false, palette: false })
      .toBuffer();
    // Apply the SVG's exact horizontal reflection after sampling. This avoids
    // direction-dependent edge rounding; the optional panel is symmetric too.
    if (previous) {
      await sharp(small).flop().png({ compressionLevel: 9, adaptiveFiltering: false, palette: false }).toFile(job.output);
    } else fs.writeFileSync(job.output, small, { flag: 'wx' });
  }
  process.stdout.write(JSON.stringify({ node: process.version, sharp: sharp.versions }));
}
main().catch(error => { process.stderr.write(String(error)); process.exitCode = 1; });
