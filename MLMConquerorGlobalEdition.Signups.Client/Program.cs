using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MLMConquerorGlobalEdition.SharedComponents.Lite;
using MLMConquerorGlobalEdition.SharedKernel.Billing;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

// ── IDIOMA ─────────────────────────────────────────────────────────────────────────────────────
// Los nueve idiomas de la aplicacion. El servidor ya decidio el de esta peticion (cookie de idioma, si no
// el del navegador si es uno de los nueve, si no ingles) y lo escribe en el appsettings.json que sirve
// (ClientConfigurationMiddleware, clave "Culture"): el navegador no puede leer la cookie porque es HttpOnly.
// Se aplica ANTES de construir el host para que el primer pintado ya salga en ese idioma.
CulturaDelCliente.Aplicar(builder.Configuration[CulturaDelCliente.ConfigurationKey]);
builder.Services.AddLocalization();

// Named client used by Signup.razor and MemberJoin.razor via IHttpClientFactory.
// En el navegador se llama directo a SignupAPI. La URL publica la sirve el servidor de Signups
// en /appsettings.json desde su configuracion (ClientConfigurationMiddleware); antes estaba fija.
builder.Services.AddHttpClient("SignupsInternal", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["SignupApiBaseUrl"] ?? "https://localhost:7005");
});

// Default client kept for any component that injects HttpClient directly.
builder.Services.AddScoped(sp =>
    new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

// ── TOKENIZACIÓN DE TARJETA ────────────────────────────────────────────────────────────────────
// ESTE REGISTRO ES EL QUE MANTIENE EL NÚMERO DE TARJETA DENTRO DEL NAVEGADOR.
//
// Este contenedor es el de WebAssembly: lo que se resuelva aquí se ejecuta en el dispositivo de la
// persona, no en nuestros servidores. El asistente teclea el PAN, se lo da a este servicio y manda
// a la API únicamente los tres identificadores que salen de él. El número no cruza la red hacia
// nosotros y nuestra infraestructura no entra en el alcance de PCI DSS por esta vía.
//
// EN PRODUCCIÓN SE CAMBIA ESTA LÍNEA Y NADA MÁS. La implementación real —Stripe.js o el iframe de
// Spreedly, por JSInterop desde aquí mismo— cumple la misma interfaz y habla directamente con la
// pasarela desde el navegador. Ni Signup.razor ni MemberJoin.razor se enteran.
//
// LO QUE NO SE PUEDE HACER: registrar esto en el contenedor del SERVIDOR (Signups/Program.cs). Allí
// hay un guardián que lanza si alguien lo intenta, porque tokenizar en el servidor obliga a que el
// PAN viaje hasta él, que es exactamente lo que esta separación evita.
builder.Services.AddScoped<ICardTokenizationService, SimulatedCardTokenizationService>();

await builder.Build().RunAsync();
