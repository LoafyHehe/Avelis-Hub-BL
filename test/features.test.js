import test from 'node:test';
import assert from 'node:assert/strict';

// Feature 1: Loadout System pure logic
function parseLoadout(raw) {
  if (!raw || typeof raw !== 'string') return null;
  const parts = raw.split('|');
  if (parts.length < 4) return null;
  return {
    slot: Number.parseInt(parts[0], 10),
    name: parts[1],
    avatarBarcode: parts[2],
    primaryWeaponBarcode: parts[3],
    secondaryWeaponBarcode: parts[4] || ''
  };
}

function serializeLoadout(loadout) {
  return `${loadout.slot}|${loadout.name}|${loadout.avatarBarcode}|${loadout.primaryWeaponBarcode}|${loadout.secondaryWeaponBarcode || ''}`;
}

// Feature 2: Recent List & Spawn Presets logic
function addRecentSpawn(existingList, barcode, title, maxItems = 10) {
  const filtered = existingList.filter(item => item.barcode !== barcode);
  filtered.unshift({ barcode, title, timestamp: Date.now() });
  return filtered.slice(0, maxItems);
}

function calculateClusterOffsets(count, radius = 1.5) {
  const offsets = [];
  for (let i = 0; i < count; i++) {
    const angle = (2 * Math.PI * i) / count;
    offsets.push({
      x: Math.cos(angle) * radius,
      z: Math.sin(angle) * radius
    });
  }
  return offsets;
}

// Feature 3: Checkpoints formatting
function formatCheckpoint(pos) {
  return `X: ${pos.x.toFixed(1)}, Y: ${pos.y.toFixed(1)}, Z: ${pos.z.toFixed(1)}`;
}

// Feature 5: Gun Tuner calculations
function calculateGunTuner(baseRpm, fireRateMultiplier, muzzleVelocityMultiplier) {
  const tunedRpm = Math.max(60, baseRpm * fireRateMultiplier);
  const fireIntervalMs = 60000 / tunedRpm;
  const tunedVelocity = 100 * muzzleVelocityMultiplier;
  return { tunedRpm, fireIntervalMs, tunedVelocity };
}

// Feature 6: Item Inspector formatting
function formatInspectorData(item) {
  const name = item.name || 'Unknown Prop';
  const barcode = item.barcode || 'Unknown Barcode';
  const entityId = item.entityId != null ? `#${item.entityId}` : 'None';
  const spawner = item.spawner || 'Map Object';
  const distance = item.distance != null ? `${item.distance.toFixed(1)}m` : '?';
  return `${name} | Barcode: ${barcode} | Entity: ${entityId} | Spawner: ${spawner} | Dist: ${distance}`;
}

// Feature 7: Stats Overlay telemetry formatting
function formatStatsOverlay(fps, ping, players, entities) {
  return {
    fpsText: `${Math.round(fps)} FPS`,
    pingText: `${Math.round(ping)} ms`,
    playersText: `${players} Online`,
    entitiesText: `${entities} Entities`
  };
}

// Unit Tests
test('Loadout System: serialize and parse correctly', () => {
  const loadout = {
    slot: 1,
    name: 'Heavy Gunner',
    avatarBarcode: 'SLZ.BONELAB.Avatar.Heavy',
    primaryWeaponBarcode: 'SLZ.BONELAB.Spawnable.MK18',
    secondaryWeaponBarcode: 'SLZ.BONELAB.Spawnable.Eder22'
  };
  const serialized = serializeLoadout(loadout);
  const parsed = parseLoadout(serialized);
  assert.deepEqual(parsed, loadout);
});

test('Recent Spawns: tracks most recent with LRU deduplication', () => {
  let list = [];
  list = addRecentSpawn(list, 'crate.ford', 'Ford (NPC)', 3);
  list = addRecentSpawn(list, 'crate.barrel', 'Explosive Barrel', 3);
  list = addRecentSpawn(list, 'crate.mk18', 'MK18 Rifle', 3);
  list = addRecentSpawn(list, 'crate.ford', 'Ford (NPC)', 3); // duplicate moves to front
  assert.equal(list.length, 3);
  assert.equal(list[0].barcode, 'crate.ford');
  assert.equal(list[1].barcode, 'crate.mk18');
  assert.equal(list[2].barcode, 'crate.barrel');
});

test('Cluster offsets: computes balanced circular arrangement', () => {
  const offsets = calculateClusterOffsets(4, 2.0);
  assert.equal(offsets.length, 4);
  assert.ok(Math.abs(offsets[0].x - 2.0) < 0.001);
  assert.ok(Math.abs(offsets[0].z - 0.0) < 0.001);
});

test('Checkpoints: coordinates format cleanly', () => {
  const text = formatCheckpoint({ x: 12.345, y: -0.5, z: 99.123 });
  assert.equal(text, 'X: 12.3, Y: -0.5, Z: 99.1');
});

test('Gun Tuner: scales fire rate and muzzle velocity properly', () => {
  const tuner = calculateGunTuner(600, 2.0, 1.5);
  assert.equal(tuner.tunedRpm, 1200);
  assert.equal(tuner.fireIntervalMs, 50); // 1200 rpm = 20 rps = 50ms interval
  assert.equal(tuner.tunedVelocity, 150);
});

test('Item Inspector: format strings include barcode, entity ID, spawner', () => {
  const summary = formatInspectorData({
    name: 'MK18 Sabrelake',
    barcode: 'SLZ.BONELAB.Spawnable.MK18',
    entityId: 104,
    spawner: 'HostPlayer',
    distance: 4.8
  });
  assert.match(summary, /MK18 Sabrelake/);
  assert.match(summary, /SLZ\.BONELAB\.Spawnable\.MK18/);
  assert.match(summary, /#104/);
  assert.match(summary, /HostPlayer/);
  assert.match(summary, /4\.8m/);
});

test('Stats Overlay: outputs correct metric labels', () => {
  const stats = formatStatsOverlay(89.7, 32.1, 4, 48);
  assert.equal(stats.fpsText, '90 FPS');
  assert.equal(stats.pingText, '32 ms');
  assert.equal(stats.playersText, '4 Online');
  assert.equal(stats.entitiesText, '48 Entities');
});
