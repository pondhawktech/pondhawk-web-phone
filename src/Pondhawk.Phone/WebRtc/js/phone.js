// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.
//
// The browser half of WebRtcPhoneProvider: JsSIP, the microphone and the speakers.
// It reports what happened and does what it is told. Every decision is in the C# half, where it is tested.
import * as JsSIP from 'jssip';

// The browser reaches the PBX directly, so there is no STUN or TURN.
const pcConfig = { iceServers: [] };
const DEFAULT = 'default';
const CALL_ID = 'X-Pondhawk-Call-Id'; // shared by the phone, the PBX and the recording

const refuse = (reason, message) => ({ reason, message });
const unknownCall = id => refuse('NotFound', `No call ${id}.`);

/** Whether the far end can send audio to an offer or answer. See "Found in step 3" in the plan. */
export function isReachable(sdp) {
  if (/^c=IN IP4 0\.0\.0\.0\s*$/m.test(sdp)) return false;
  const addresses = [...sdp.matchAll(/^a=candidate:\S+ 1 udp \S+ (\S+) /gim)].map(m => m[1]);
  return addresses.some(address => !address.endsWith('.local'));
}

/** What a message from the PBX says about recording, or null when it is about something else. */
/** The quality of a call so far, from its connection's statistics; null before any audio arrived. */
export function callQuality(stats) {
  let inbound, pair;
  stats.forEach(s => {
    if (s.type === 'inbound-rtp' && s.kind === 'audio') inbound = s;
    if (s.type === 'candidate-pair' && s.nominated && s.state === 'succeeded') pair = s;
  });
  if (!inbound || !(inbound.packetsReceived > 0)) return null;
  const lost = Math.max(0, inbound.packetsLost ?? 0);
  const round = (n, places) => Math.round(n * 10 ** places) / 10 ** places;
  return {
    packetLossPercent: round(100 * lost / (lost + inbound.packetsReceived), 2),
    jitterMilliseconds: round((inbound.jitter ?? 0) * 1000, 1),
    roundTripMilliseconds: pair?.responsesReceived > 0
      ? round(1000 * pair.totalRoundTripTime / pair.responsesReceived, 1)
      : round(1000 * (pair?.currentRoundTripTime ?? 0), 1),
  };
}

export function parseRecording(body) {
  try {
    const { type, state, id, reason } = JSON.parse(body);
    if (type !== 'recording' || typeof state !== 'string') return null;
    return { recording: state, recordingId: typeof id === 'string' ? id : null, cause: typeof reason === 'string' ? reason : null };
  } catch { return null; }
}

function microphoneProblem(error) {
  switch (error?.name) {
    case 'NotAllowedError': return 'The browser may not use the microphone. Allow it for this site.';
    case 'NotFoundError': return 'No microphone was found.';
    case 'NotReadableError': return 'The microphone is in use by another program.';
    default: return navigator.mediaDevices ? `The microphone could not be opened: ${error?.message ?? error}`
      : 'The browser allows the microphone only on a secure (https) page.';
  }
}

export function createPhone(dotnet) {
  const calls = new Map();
  const chosen = { input: DEFAULT, output: DEFAULT };
  let ua, socket, generation = 0, releaseTab, stopped = false, current;

  const emit = event => {
    if (!stopped) dotnet.invokeMethodAsync('Receive', JSON.stringify(event)).catch(() => {});
  };

  // ---- Devices ----

  async function capture() {
    const open = id => navigator.mediaDevices.getUserMedia({
      audio: {
        echoCancellation: true, noiseSuppression: true, autoGainControl: true,
        ...(id === DEFAULT ? {} : { deviceId: { exact: id } }),
      },
    });
    try {
      return await open(chosen.input);
    } catch (error) {
      if (chosen.input === DEFAULT || !['NotFoundError', 'OverconstrainedError'].includes(error.name)) throw error;
      const stream = await open(DEFAULT);
      chosen.input = DEFAULT;
      reportRoute('The chosen microphone is gone. The default one is in use.');
      return stream;
    }
  }

  const stopStream = stream => stream?.getTracks().forEach(track => track.stop());
  const reportRoute = problem => emit({ type: 'route', input: chosen.input, output: chosen.output, message: problem });

  async function listDevices() {
    const found = (await navigator.mediaDevices?.enumerateDevices() ?? [])
      .filter(d => d.deviceId && d.deviceId !== 'communications' && d.kind !== 'videoinput')
      .map(d => ({ id: d.deviceId, name: d.label, input: d.kind === 'audioinput' }));
    // Until the microphone is allowed the browser names nothing, but its default always works.
    for (const input of [true, false]) {
      if (!found.some(d => d.input === input && d.id === DEFAULT)) found.unshift({ id: DEFAULT, name: '', input });
    }
    return found;
  }

  async function useMicrophone(call) {
    const sender = call.session?.connection?.getSenders().find(s => s.track?.kind === 'audio');
    if (!sender) return;
    const stream = await capture();
    if (!calls.has(call.id)) return stopStream(stream);
    const [track] = stream.getAudioTracks();
    track.enabled = sender.track.enabled; // a muted or held call stays silent
    await sender.replaceTrack(track);
    stopStream(call.microphone);
    call.microphone = stream;
  }

  // A new element each time: Chrome can refuse to move one that is already playing a call.
  async function useSpeaker(call, stream) {
    const speaker = new Audio();
    if (chosen.output !== DEFAULT) await speaker.setSinkId(chosen.output);
    if (!calls.has(call.id)) return;
    stream ??= call.speaker?.srcObject;
    if (call.speaker) call.speaker.srcObject = null;
    call.speaker = speaker;
    speaker.muted = call.hushed;
    if (!stream) return;
    speaker.srcObject = stream;
    // Not awaited: it settles only when audio arrives, which a held call has none of.
    speaker.play().catch(error => {
      if (call.speaker === speaker) emit({ type: 'diagnostic', message: `The speaker did not start: ${error.message}` });
    });
  }

  /** Plays a call's audio, on the default speaker if the chosen one fails. */
  async function play(call, stream) {
    try {
      await useSpeaker(call, stream);
    } catch {
      chosen.output = DEFAULT;
      reportRoute('The chosen speaker could not be used. The default one is in use.');
      await useSpeaker(call, stream);
    }
  }

  async function devicesChanged() {
    const devices = await listDevices();
    emit({ type: 'devices', devices });
    const gone = (id, input) => !devices.some(d => d.input === input && d.id === id);
    const lost = [];
    if (gone(chosen.input, true)) { chosen.input = DEFAULT; lost.push('microphone'); }
    if (gone(chosen.output, false)) { chosen.output = DEFAULT; lost.push('speaker'); }
    for (const call of calls.values()) {
      if (call.microphone?.getAudioTracks()[0]?.readyState === 'ended') await useMicrophone(call).catch(() => {});
      if (lost.includes('speaker')) await useSpeaker(call);
    }
    if (lost.length) reportRoute(`The chosen ${lost.join(' and ')} is gone. The default one is in use.`);
  }

  // ---- Registration ----

  // Two tabs with the same extension would take each other's calls, so one tab holds a lock.
  const takeTab = name => new Promise(resolve => {
    if (!navigator.locks) return resolve(() => {});
    navigator.locks.request(name, { ifAvailable: true }, lock => {
      if (!lock) return resolve(null);
      return new Promise(release => resolve(release));
    });
  });

  function stopUa() {
    generation++;
    const old = ua;
    ua = undefined;
    current = undefined;
    old?.stop(); // ends every call and unregisters
    releaseTab?.();
    releaseTab = undefined;
  }

  async function startUa(options) {
    stopUa();
    const mine = generation;
    const fail = (reason, message) => { if (mine === generation) emit({ type: 'registration-refused', reason, message }); };

    const release = await takeTab(`pondhawk-phone:${options.user}@${options.domain}`);
    if (!release) return fail('InvalidState', 'The phone is already open in another tab.');
    if (mine !== generation) return release();
    releaseTab = release;
    current = options;

    // Before registering, because Chrome hides this computer's address until the microphone is allowed, and a
    // call made then has no audio. The tracks are stopped so that the microphone is in use only during calls.
    try {
      stopStream(await capture());
    } catch (error) {
      fail('AudioDeviceUnavailable', microphoneProblem(error));
      if (mine === generation) stopUa();
      return;
    }
    if (mine !== generation) return;
    devicesChanged().catch(() => {});

    try {
      socket = new JsSIP.WebSocketInterface(options.server);
      ua = new JsSIP.UA({
        sockets: [socket],
        uri: `sip:${options.user}@${options.domain}`,
        password: options.password,
        authorization_user: options.authorizationUser ?? undefined,
        display_name: options.displayName ?? undefined,
        user_agent: options.userAgent ?? undefined,
        register: false, // every registration goes through the provider, which may ask the app first
        register_expires: options.expires,
        connection_recovery_min_interval: 2,
        connection_recovery_max_interval: Math.max(2, options.retry),
        session_timers: false,
        no_answer_timeout: 86400, // the caller and the PBX decide how long a call rings
      });
    } catch (error) {
      fail('InvalidState', `The phone's settings are not valid: ${error.message}`);
      stopUa();
      return;
    }

    const on = (name, handler) => ua.on(name, e => { if (mine === generation) handler(e); });
    let reconnected = false;
    // JsSIP registers by itself on a new connection once it has registered. Turning that off here, before it
    // does, sends nothing: the closed connection already ended the registration.
    on('connected', () => { ua.unregister(); emit({ type: 'connected' }); });
    // With a listener, JsSIP leaves renewing to it.
    on('registrationExpiring', () => emit({ type: 'expiring' }));
    on('registered', () => {
      emit({ type: 'registered' });
      if (reconnected) announceCalls();
      reconnected = false;
    });
    on('registrationRefreshed', () => emit({ type: 'registered' }));
    // JsSIP reports the failure before it marks itself unregistered. Stopping it then, as the provider does after a
    // refused login, would send an un-REGISTER, which the PBX refuses too: two more failures for fail2ban. So the
    // report waits until JsSIP is done.
    on('registrationFailed', e => queueMicrotask(() => emit({ type: 'registration-failed', cause: e.cause, status: e.response?.status_code })));
    on('disconnected', e => { reconnected = true; emit({ type: 'disconnected', status: e?.code }); });
    on('newRTCSession', ({ originator, session, request }) => {
      if (originator !== 'remote') return;
      const call = track(crypto.randomUUID());
      attach(call, session);
      emit({
        type: 'incoming', callId: call.id,
        number: session.remote_identity?.uri?.user ?? request?.from?.uri?.user ?? '',
        name: session.remote_identity?.display_name || null,
        recordingId: request?.getHeader?.(CALL_ID) ?? null,
      });
    });
    // The PBX says here whether it records. It names the call by its Call-ID, which starts JsSIP's id of the session.
    on('newMessage', ({ originator, request }) => {
      if (originator !== 'remote') return;
      const call = [...calls.values()].find(c => c.session?.id?.startsWith(request.call_id));
      const said = call && parseRecording(request.body);
      if (said) emit({ type: 'recording', callId: call.id, ...said });
    });
    ua.start();
  }

  // The PBX goes on using the connection a call was made on. Without this it would report the other party
  // hanging up to a connection that is gone.
  function announceCalls() {
    for (const call of calls.values()) if (call.connected) call.session.renegotiate();
  }

  // ---- Calls ----

  function track(id) {
    const call = { id, muted: false, hushed: false };
    calls.set(id, call);
    return call;
  }

  function finish(call, event) {
    if (!calls.delete(call.id)) return;
    clearInterval(call.measuring);
    stopStream(call.microphone);
    if (call.speaker) call.speaker.srcObject = null;
    emit({ type: 'ended', callId: call.id, ...call.problem, ...event, quality: call.quality ?? null });
  }

  // A closed connection reports nothing, so the quality is measured while the call lasts.
  async function measure(call) {
    const connection = call.session?.connection;
    if (!connection || connection.connectionState === 'closed') return;
    const quality = callQuality(await connection.getStats());
    if (quality) call.quality = quality;
  }

  function applyMute(call) {
    if (call.speaker) call.speaker.muted = call.hushed;
    for (const t of call.microphone?.getAudioTracks() ?? []) if (call.muted) t.enabled = false;
    if (!call.session?.connection || call.session.isEnded()) return;
    if (call.muted) call.session.mute({ audio: true }); else call.session.unmute({ audio: true });
  }

  function attach(call, session) {
    call.session = session;
    const listen = pc => pc.addEventListener('track', e => play(call, e.streams[0] ?? new MediaStream([e.track])));
    if (session.connection) listen(session.connection); else session.on('peerconnection', e => listen(e.peerconnection));

    session.on('sdp', e => {
      if (e.originator !== 'local' || call.accepted || isReachable(e.sdp)) return;
      call.problem = {
        reason: 'MediaFailure',
        message: 'The browser hides this computer\'s network address, so the call would have no audio. Allow the microphone and try again.',
      };
      session.terminate(session.direction === 'incoming' ? { status_code: 480 } : {});
    });
    session.on('progress', e => {
      if (e.originator !== 'remote') return;
      emit({ type: 'state', callId: call.id, state: e.response?.body ? 'EarlyMedia' : 'OutgoingRinging' });
    });
    session.on('accepted', () => { call.accepted = true; emit({ type: 'state', callId: call.id, state: 'Connecting' }); });
    session.on('confirmed', () => {
      call.connected = true;
      applyMute(call);
      emit({ type: 'state', callId: call.id, state: 'Connected' });
      call.measuring ??= setInterval(() => measure(call).catch(() => {}), 2000);
    });
    for (const name of ['hold', 'unhold']) {
      // Our own hold is reported when the PBX agrees to it, not when we ask. See hold() below.
      session.on(name, e => { if (e.originator === 'remote') emit({ type: 'remote-hold', callId: call.id, held: name === 'hold' }); });
    }
    for (const name of ['ended', 'failed']) {
      session.on(name, e => finish(call, { originator: e.originator, cause: e.cause, status: e.message?.status_code }));
    }
  }

  /** Opens the microphone for a call, unless the call ends first. */
  async function withMicrophone(call, next) {
    try {
      call.microphone = await capture();
    } catch (error) {
      call.problem = { reason: 'AudioDeviceUnavailable', message: microphoneProblem(error) };
      if (call.session && !call.session.isEnded()) call.session.terminate({ status_code: 480 });
      else finish(call, { originator: 'system' });
      return;
    }
    if (!calls.has(call.id)) return stopStream(call.microphone);
    try {
      applyMute(call);
      next();
    } catch (error) {
      call.problem = { reason: 'ProviderFault', message: error.message };
      if (call.session && !call.session.isEnded()) call.session.terminate();
      else finish(call, { originator: 'system' });
    }
  }

  const established = (id, action) => {
    const call = calls.get(id);
    if (!call) return unknownCall(id);
    if (!call.connected) return refuse('InvalidState', 'The call is not connected.');
    return action(call) ?? null;
  };

  function refer(call, destination, replaces) {
    const report = (progress, e) => emit({
      type: 'transfer', callId: call.id, progress, cause: e?.cause,
      status: e?.status_line?.status_code ?? e?.response?.status_code,
    });
    const sent = call.session.refer(destination, {
      ...(replaces ? { replaces } : {}),
      eventHandlers: {
        requestSucceeded: () => report('Accepted'),
        requestFailed: e => report('Failed', e),
        trying: () => report('Trying'),
        progress: () => report('Ringing'),
        accepted: () => report('Succeeded'),
        failed: e => report('Failed', e),
      },
    });
    return sent ? null : refuse('InvalidState', 'The call cannot be transferred now.');
  }

  const checked = destination => JsSIP.Utils.normalizeTarget(destination, ua?.configuration.uri.host) ? null
    : refuse('InvalidDestination', `"${destination}" cannot be called.`);

  // ---- Page events ----

  const onDevices = () => devicesChanged().catch(() => {});
  const onWake = () => { if (document.visibilityState === 'visible' && ua) emit({ type: 'wake' }); };
  const onLeave = () => ua?.stop();
  navigator.mediaDevices?.addEventListener('devicechange', onDevices);
  document.addEventListener('visibilitychange', onWake);
  addEventListener('online', onWake);
  addEventListener('pagehide', onLeave);

  // Each returns null when accepted, or why not. Accepted is not done: events report what happens.
  const operations = {
    register(options) {
      // The same extension with a new password or name keeps the user agent, and with it every call in progress.
      const same = ua && current && ['server', 'user', 'domain', 'authorizationUser'].every(k => current[k] === options[k]);
      if (same) {
        ua.set('password', options.password);
        if (options.displayName) ua.set('display_name', options.displayName);
        current = options;
        if (ua.isConnected()) emit({ type: 'connected' });
        return null;
      }
      startUa(options).catch(error => emit({ type: 'registration-refused', reason: 'ProviderFault', message: String(error) }));
      return null;
    },
    unregister() { stopUa(); return null; },
    // After a refused login, or when another computer took over: no more registering, but calls in progress go on.
    // Unregistering sends nothing unless this phone is registered. With no call, the phone stops altogether.
    standDown() {
      if (!ua) return null;
      if (calls.size === 0) { stopUa(); return null; }
      if (ua.isRegistered()) ua.unregister();
      return null;
    },
    refresh() { if (ua?.isConnected()) ua.register(); return null; },

    // For a connection that is dead but not closed, as when the VPN drops. JsSIP then connects again.
    reconnect() {
      const { ondisconnect } = socket ?? {};
      if (!ua?.isConnected()) return null;
      socket.disconnect();
      ondisconnect(true, 1006, 'No reply');
      return null;
    },

    call(id, destination) {
      if (!ua?.isRegistered()) return refuse('NetworkUnavailable', 'The phone is not registered.');
      const problem = checked(destination);
      if (problem) return problem;
      const call = track(id);
      withMicrophone(call, () => attach(call, ua.call(destination, {
        mediaStream: call.microphone, pcConfig, extraHeaders: [`${CALL_ID}: ${id}`],
      })));
      return null;
    },
    answer(id) {
      const call = calls.get(id);
      if (!call) return unknownCall(id);
      if (call.answering || call.session?.direction !== 'incoming') return refuse('InvalidState', 'The call is not ringing.');
      call.answering = true;
      withMicrophone(call, () => call.session.answer({ mediaStream: call.microphone, pcConfig }));
      return null;
    },
    reject(id, status) {
      const call = calls.get(id);
      if (!call?.session) return unknownCall(id);
      if (call.accepted) return refuse('InvalidState', 'The call is already answered.');
      call.session.terminate({ status_code: status });
      return null;
    },
    hangUp(id) {
      const call = calls.get(id);
      if (!call) return unknownCall(id);
      if (call.session) call.session.terminate(); else finish(call, { originator: 'local', cause: 'Canceled' });
      return null;
    },
    hold(id, held) {
      return established(id, call => {
        const done = () => emit({ type: 'local-hold', callId: id, held });
        const sent = held ? call.session.hold({}, done) : call.session.unhold({}, done);
        return sent ? null : refuse('InvalidState', held ? 'The call cannot be held now.' : 'The call cannot be resumed now.');
      });
    },
    mute(id, outgoing, incoming) {
      const call = calls.get(id);
      if (!call) return unknownCall(id);
      call.muted = outgoing;
      call.hushed = incoming;
      applyMute(call);
      return null;
    },
    dtmf(id, tone, milliseconds) {
      return established(id, call => {
        const sender = call.session.connection.getSenders().find(s => s.track?.kind === 'audio')?.dtmf;
        if (!sender?.canInsertDTMF) return refuse('MediaFailure', 'This call cannot send keypad tones.');
        sender.insertDTMF(sender.toneBuffer + tone, milliseconds, 70);
        return null;
      });
    },
    // The PBX answers this with 200 even when it does nothing. What it did comes as a message.
    record(id, on) {
      return established(id, call => { call.session.sendInfo('text/plain', undefined, { extraHeaders: [`Record: ${on ? 'on' : 'off'}`] }); });
    },
    blindTransfer(id, destination) {
      return established(id, call => checked(destination) ?? refer(call, destination));
    },
    attendedTransfer(id, consultationId, destination) {
      return established(id, call => established(consultationId, consultation =>
        checked(destination) ?? refer(call, destination, consultation.session)));
    },
    async selectDevices(input, output) {
      const before = { ...chosen };
      if (input) chosen.input = input;
      if (output) chosen.output = output;
      try {
        for (const call of calls.values()) {
          if (input) await useMicrophone(call);
          if (output) await useSpeaker(call);
        }
      } catch (error) {
        Object.assign(chosen, before);
        const problem = `The device could not be used: ${error.message}`;
        reportRoute(problem); // the runtime does not pass refusals on to the user
        return refuse('AudioDeviceUnavailable', problem);
      }
      reportRoute();
      return null;
    },
  };

  return {
    async invoke(operation, ...args) {
      try {
        const refusal = await operations[operation](...args);
        return refusal ? JSON.stringify(refusal) : null;
      } catch (error) {
        return JSON.stringify(refuse('ProviderFault', `${operation}: ${error?.message ?? error}`));
      }
    },
    async devices() { return JSON.stringify({ devices: await listDevices(), ...chosen }); },
    register(json) { return this.invoke('register', JSON.parse(json)); },
    stop() {
      stopped = true;
      navigator.mediaDevices?.removeEventListener('devicechange', onDevices);
      document.removeEventListener('visibilitychange', onWake);
      removeEventListener('online', onWake);
      removeEventListener('pagehide', onLeave);
      stopUa();
      for (const call of [...calls.values()]) finish(call, {});
    },
  };
}
