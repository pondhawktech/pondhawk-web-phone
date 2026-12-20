// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Pondhawk.Phone.PbxCheck;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
await builder.Build().RunAsync();
