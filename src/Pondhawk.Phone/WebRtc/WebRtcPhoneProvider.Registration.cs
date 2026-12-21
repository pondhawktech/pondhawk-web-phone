// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.WebRtc;

/// <summary>
/// Registration, and the retry loop that belongs to the provider (D-2).
/// </summary>
/// <remarks>
/// JsSIP connects the WebSocket again by itself. What it does not do is register again after the PBX
/// answers with an error, or notice a connection that is dead but not closed. Both are here. Every
/// registration after the first also comes here (<see cref="Renew"/>), because the app may have to
/// say first whether this is still the user's newest sign-in.
/// </remarks>
internal sealed partial class WebRtcPhoneProvider
{
    private sealed class Registration
    {
        public AccountId AccountId { get; set; }

        public ProviderRegistrationOptions? Options { get; set; }

        public bool Wanted { get; set; }

        public RegistrationState State { get; set; } = RegistrationState.Unregistered;

        public int Attempts { get; set; }

        /// <summary>Whether the PBX has accepted this login once, after which the app is asked first.</summary>
        public bool Accepted { get; set; }

        public bool Asking { get; set; }

        /// <summary>Changes with each register and unregister, so that a late answer from the app is ignored.</summary>
        public int Generation { get; set; }
    }

    /// <inheritdoc />
    public async Task<ProviderOperationResult> RegisterAsync(
        AccountId accountId,
        ProviderRegistrationOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_gate)
        {
            _registration.AccountId = accountId;
            _registration.Options = options;
            _registration.Wanted = true;
            _registration.Attempts = 0;
            _registration.Accepted = false;
            _registration.Generation++;
            _registration.State = RegistrationState.Registering;
            SetTimer(null);
        }

        if ((options.ServerAddress ?? _options.Server?.AbsoluteUri) is not { } server)
        {
            lock (_gate)
            {
                GiveUp(PhoneFailure.Create(PhoneFailureReason.InvalidState, "The login does not say where the PBX is."));
            }

            return ProviderOperationResult.Refused(PhoneFailureReason.InvalidState, "The login does not say where the PBX is.");
        }

        var request = new EngineRegistration(
            server,
            options.Domain,
            options.UserName,
            options.Password,
            options.AuthorizationName,
            options.DisplayName,
            _userAgent,
            (int)options.Expiry.TotalSeconds,
            (int)options.RetryInterval.TotalSeconds);

        var result = await GuardAsync("register", () => _engine.RegisterAsync(request, cancellationToken))
            .ConfigureAwait(false);

        if (!result.Accepted)
        {
            lock (_gate)
            {
                GiveUp(result.Failure!);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<ProviderOperationResult> UnregisterAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _registration.Wanted = false;
            _registration.Generation++;
            SetTimer(null);
        }

        var result = await InvokeAsync("unregister", cancellationToken).ConfigureAwait(false);

        if (result.Accepted)
        {
            SetRegistration(RegistrationState.Unregistered, null);
        }

        return result;
    }

    private void OnRegistrationEvent(EngineEvent e)
    {
        if (!_registration.Wanted)
        {
            return;
        }

        switch (e.Type)
        {
            case "connected" or "expiring" or "wake":
                Renew();
                break;

            case "registered":
                _registration.Attempts = 0;
                _registration.Accepted = true;
                SetTimer(_options.ConnectionCheckInterval);

                // Also reported each time the registration is renewed, which is not news.
                if (_registration.State != RegistrationState.Registered)
                {
                    SetRegistration(RegistrationState.Registered, null);
                }

                break;

            case "registration-refused":
                GiveUp(FailureMap.Create(e));
                break;

            case "registration-failed" when e.Cause == "Connection Error":
                // The connection closed. "disconnected" follows and is the one that counts.
                break;

            case "registration-failed" when FailureMap.IsRefusedLogin(e):
                GiveUp(FailureMap.Create(e with { Message = "The PBX refused this login." }));
                Send("standDown");
                break;

            case "registration-failed" when e.Cause == "Request Timeout":
                // Connected, but nobody is there. Only a new connection can fix that, and closing
                // this one reports "disconnected", which counts the attempt.
                SetTimer(null);
                Send("reconnect");
                break;

            case "registration-failed":
                Retry(FailureMap.Create(e), _registration.Options!.RetryInterval);
                break;

            case "disconnected":
                // JsSIP is already waiting to connect again. It does not say when.
                Retry(
                    new PhoneFailure(
                        PhoneFailureReason.NetworkUnavailable,
                        "The PBX cannot be reached.",
                        FailureMap.Diagnostics(e)),
                    delay: null);
                break;

            default:
                break;
        }
    }

    private void Retry(PhoneFailure failure, TimeSpan? delay)
    {
        _registration.Attempts++;

        if (_registration.Options!.MaximumRetries is > 0 and var maximum && _registration.Attempts > maximum)
        {
            GiveUp(failure);
            Send("standDown");
            return;
        }

        SetTimer(delay);
        SetRegistration(RegistrationState.Retrying, failure, delay is null ? null : _time.GetUtcNow() + delay);
    }

    private void GiveUp(PhoneFailure failure)
    {
        _registration.Wanted = false;
        SetTimer(null);
        SetRegistration(RegistrationState.Failed, failure);
    }

    private void SetRegistration(RegistrationState state, PhoneFailure? failure, DateTimeOffset? nextRetryAt = null)
    {
        _registration.State = state;

        Emit(new RegistrationStateChangedEvent(
            _registration.AccountId,
            state,
            _registration.Attempts > 0 ? _registration.Attempts : null,
            nextRetryAt,
            failure));
    }

    private void OnTimer()
    {
        lock (_gate)
        {
            // Both a retry and a check: registering again is how a SIP phone asks "are you there?".
            // The reply, or the lack of one, arrives as an event and sets the timer again.
            Renew();
        }
    }

    /// <summary>Registers again, after asking the app whether this is still the user's newest sign-in.</summary>
    private void Renew()
    {
        var registration = _registration;

        if (!registration.Wanted || registration.Asking)
        {
            return;
        }

        if (!registration.Accepted || registration.Options?.IsCurrent is not { } isCurrent)
        {
            Send("refresh");
            return;
        }

        registration.Asking = true;
        var generation = registration.Generation;
        _ = Task.Run(async () =>
        {
            var current = await AskAsync(isCurrent).ConfigureAwait(false);

            lock (_gate)
            {
                registration.Asking = false;

                if (generation != registration.Generation)
                {
                    // A new registration began while this one asked, and its own renewal waited for the answer.
                    Renew();
                    return;
                }

                if (!registration.Wanted || current is null)
                {
                    return;
                }

                if (current.Value)
                {
                    Send("refresh");
                }
                else
                {
                    GiveUp(PhoneFailure.Create(PhoneFailureReason.InUseElsewhere, "This phone is in use on another computer."));
                    Send("standDown");
                }
            }
        });
    }

    /// <returns>The app's answer; true when it cannot answer; null when the phone is stopping.</returns>
    private async Task<bool?> AskAsync(Func<CancellationToken, Task<bool>> isCurrent)
    {
        using var timeout = new CancellationTokenSource(_options.CurrentCheckTimeout, _time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, timeout.Token);

        try
        {
            return await isCurrent(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception)
        {
            WebRtcLog.CurrentCheckFailed(_logger, exception);
            return true;
        }
    }

    private void SetTimer(TimeSpan? delay) =>
        _timer.Change(delay ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
}
