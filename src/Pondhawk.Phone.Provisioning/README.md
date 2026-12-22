# Pondhawk.Phone.Provisioning

For the ASP.NET Core server of an app that uses the Pondhawk web phone. It gives each agent their own extension on
the PBX the first time they need one, keeps its password encrypted in the app's database, and serves the signed-in
user's login to their phone. It remembers each user's newest sign-in, so that two computers don't take turns with the
calls.

```csharp
builder.Services.AddScoped<IAgentPhoneStore, MyAgentPhoneStore>();   // the app's own table, one row per user
builder.Services.AddPhoneProvisioning(options =>
{
    options.Server = new Uri("wss://pbx.example.internal:8089/ws");
    options.Domain = "pbx.example.internal";
    builder.Configuration.GetSection("Phone:MasterKeys").Bind(options.MasterKeys);
    options.CurrentMasterKey = builder.Configuration["Phone:CurrentMasterKey"];
});
builder.Services.AddPbxProvisioningService(options => builder.Configuration.GetSection("Pbx").Bind(options));

app.MapPhoneLogin(displayName: user => user.Identity?.Name ?? "Agent");   // at /phone/, for signed-in users
```

`AgentPhones` gives, removes and renews agents' extensions from the app's admin pages. The extensions are made by
the Pondhawk PBX's provisioning service.

Documentation: [give the phone its login](https://github.com/pondhawktech/pondhawk-web-phone#give-the-phone-its-login)
