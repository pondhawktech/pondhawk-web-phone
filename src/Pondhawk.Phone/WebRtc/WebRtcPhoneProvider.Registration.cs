// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.WebRtc;

/// <summary>
/// Registration, and the retry loop that belongs to the provider (D-2).
/// </summary>
/// <remarks>
/// JsSIP connects the WebSocket again by itself, and registers when it does. What it does not do is
/// register again after the PBX answers with an error, or notice a connection that is dead but not
/// closed. Both are here.
/// </remarks>
public sealed partial class WebRtcPhoneProvider
{
    private sealed class Registration
    {
        public AccountId AccountId { get; set; }

        public ProviderRegistrationOptions? Options { get; set; }

        public bool Wanted { get; set; }

        public RegistrationState State { get; set; } = RegistrationState.Unregistered;

        public int Attempts { get; set; }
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
            _registration.State = RegistrationState.Registering;
            SetTimer(null);
        }

        var request = new EngineRegistration(
            _options.Server.AbsoluteUri,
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
            case "registered":
                _registration.Attempts = 0;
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
                Send("unregister");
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
            Send("unregister");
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
            if (!_registration.Wanted)
            {
                return;
            }
        }

        // Both a retry and a check: registering again is how a SIP phone asks "are you there?".
        // The reply, or the lack of one, arrives as an event and sets the timer again.
        Send("refresh");
    }

    private void SetTimer(TimeSpan? delay) =>
        _timer.Change(delay ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
}
