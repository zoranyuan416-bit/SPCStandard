import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const page = fs.readFileSync(path.join(root, 'SPCStandard/Pages/ProcessCapability.cshtml'), 'utf8');
const service = fs.readFileSync(path.join(root, 'SPCStandard/Services/ProcessCapabilityService.cs'), 'utf8');
const contracts = fs.readFileSync(path.join(root, 'SPCStandard/Contracts/ProcessCapabilityContracts.cs'), 'utf8');
const script = fs.readFileSync(path.join(root, 'SPCStandard/wwwroot/js/process-capability.js'), 'utf8');
const css = fs.readFileSync(path.join(root, 'SPCStandard/wwwroot/css/process-capability.css'), 'utf8');

assert.match(contracts, /api\/spc\/process-capability/);
for (const field of ['N', 'ValidCount', 'InvalidCount', 'Mean', 'Sigma', 'Target', 'Lsl', 'Usl', 'Cp', 'Cpk', 'Pp', 'Ppk', 'PassRatio']) assert.match(contracts, new RegExp(field));
assert.match(service, /MovingRangeD2/);
assert.match(service, /WithinSubgroupSigma/);
assert.match(service, /SampleSigma/);
assert.match(service, /invalid.*不按零/s);
for (const field of ['cap-machine', 'cap-month', 'cap-zone', 'cap-temperature', 'cap-parameter', 'cap-unit', 'cap-print']) assert.match(page, new RegExp(field));
for (const field of ['trendSvg', 'distributionSvg', 'window.print', "credentials: 'same-origin'"]) assert.ok(script.includes(field), `missing ${field}`);
assert.match(css, /@media print/);
assert.match(css, /grid-template-columns/);

console.log('process capability static frontend checks passed');
