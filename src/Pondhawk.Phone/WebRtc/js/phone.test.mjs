// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.
import assert from 'node:assert/strict';
import test from 'node:test';
import { callQuality, isReachable, parseRecording } from './phone.js';

const sdp = (connection, ...candidates) => ['v=0', 'm=audio 5000 UDP/TLS/RTP/SAVPF 0', `c=IN IP4 ${connection}`,
  ...candidates.map(c => `a=candidate:1 1 ${c} typ host`), ''].join('\r\n');

test('an address the PBX can send to', () => {
  assert.ok(isReachable(sdp('10.0.0.3', 'udp 2122260223 10.0.0.3 5000')));
});
test('one real address among hidden ones is enough', () => {
  assert.ok(isReachable(sdp('10.0.0.3', 'udp 1 0f1e.local 5000', 'udp 2 10.0.0.3 5001')));
});
test('a hidden address makes a silent call', () => {
  assert.ok(!isReachable(sdp('0.0.0.0', 'udp 2122260223 0f1e2d3c-aaaa.local 5000')));
  assert.ok(!isReachable(sdp('10.0.0.3', 'udp 2122260223 0f1e2d3c-aaaa.local 5000')));
});
test('0.0.0.0 means hold to the PBX', () => {
  assert.ok(!isReachable(sdp('0.0.0.0', 'udp 2122260223 10.0.0.3 5000')));
});
test('no address, or TCP only', () => {
  assert.ok(!isReachable(sdp('10.0.0.3')));
  assert.ok(!isReachable(sdp('10.0.0.3', 'tcp 1518280447 10.0.0.3 9')));
});
test('what the PBX says about recording', () => {
  assert.deepEqual(parseRecording('{"type": "recording", "state": "on", "id": "app-1"}'), { recording: 'on', recordingId: 'app-1', cause: null });
  assert.equal(parseRecording('{"type": "recording", "state": "on", "reason": "failed"}').cause, 'failed');
});
test('other messages are not about recording', () => {
  for (const body of ['Hello', '', undefined, 'null', '{"type": "chat", "state": "on"}', '{"type": "recording"}']) assert.equal(parseRecording(body), null);
});

test('call quality comes from the received audio and the connection in use', () => {
  const stats = new Map([
    ['in', { type: 'inbound-rtp', kind: 'audio', packetsReceived: 990, packetsLost: 10, jitter: 0.0123 }],
    ['old', { type: 'candidate-pair', nominated: false, state: 'failed', totalRoundTripTime: 9, responsesReceived: 1 }],
    ['pair', { type: 'candidate-pair', nominated: true, state: 'succeeded', totalRoundTripTime: 0.5, responsesReceived: 10 }],
  ]);
  assert.deepEqual(callQuality(stats), { packetLossPercent: 1, jitterMilliseconds: 12.3, roundTripMilliseconds: 50 });
  assert.equal(callQuality(new Map([['in', { type: 'inbound-rtp', kind: 'audio', packetsReceived: 0 }]])), null);
});
