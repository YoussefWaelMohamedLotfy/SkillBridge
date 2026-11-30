using System.Security.Cryptography;
using XenoAtom.Terminal;
using XenoAtom.Terminal.UI;
using XenoAtom.Terminal.UI.Controls;

var apiEndpoint =
    Environment.GetEnvironmentVariable("services__skillbridge-api__https__0")
    ?? Environment.GetEnvironmentVariable("services__skillbridge-api__http__0")
    ?? "Standalone (not launched via Aspire)";

var rabbitEndpoint =
    Environment.GetEnvironmentVariable("ConnectionStrings__rabbitmq") is not null
        ? "Connected (via Aspire)"
        : "Not configured";

if (Console.IsInputRedirected || Console.IsOutputRedirected)
{
    Console.WriteLine("SkillBridge Webhook Debugger TUI");
    Console.WriteLine($"API Endpoint : {apiEndpoint}");
    Console.WriteLine($"RabbitMQ     : {rabbitEndpoint}");
    Console.WriteLine("Interactive terminal not detected (stdin/stdout redirected).");
    Console.WriteLine("Run directly in a terminal to launch the interactive TUI:");
    Console.WriteLine("  dotnet run --project src/Apps/SkillBridge.WebhookDebugger.TUI");

    using var shutdown = new ManualResetEventSlim(false);
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        shutdown.Set();
    };
    shutdown.Wait();
    return;
}

var isCapturing = new State<bool>(true);
var verifySignatures = new State<bool>(true);
var followTail = new State<bool>(true);
var exitRequested = new State<bool>(false);

var totalEvents = new State<int>(3);
var successCount = new State<int>(3);
var failureCount = new State<int>(0);
var lastEventSummary = new State<string>("POST /webhooks/telegram  •  200 OK  •  42 ms");
var latestPayload = new State<string>(
    """
    Headers:
      X-SkillBridge-Event: telegram.message.received
      X-Signature-256: sha256=9f86d081884c7d659a2feaa0c55ad015
      Content-Type: application/json

    Body:
    {
      "eventId": "evt_01J9XK2B4M",
      "source": "telegram",
      "chatId": 48291034,
      "text": "/skills search dotnet",
      "receivedAt": "2026-12-01T00:35:12Z"
    }
    """);

var sparkline = new Sparkline([34, 48, 42]);

var logControl = new LogControl
{
    FollowTail = true,
    WrapText = true,
};

logControl.AppendMarkupLine("[dim]00:34:05[/] [bold green]200 OK [/] [cyan]POST[/] /webhooks/telegram [dim](34 ms)[/]");
logControl.AppendMarkupLine("[dim]00:34:39[/] [bold green]200 OK [/] [cyan]POST[/] /webhooks/identity/user.updated [dim](48 ms)[/]");
logControl.AppendMarkupLine("[dim]00:35:12[/] [bold green]200 OK [/] [cyan]POST[/] /webhooks/telegram [dim](42 ms)[/]");

var sampleRoutes = new[]
{
    ("/webhooks/telegram", "telegram.message.received"),
    ("/webhooks/identity", "keycloak.user.synced"),
    ("/webhooks/notifications", "delivery.completed"),
};

void SimulateWebhook(bool isFailure)
{
    if (!isCapturing.Value)
    {
        logControl.AppendMarkupLine("[dim]Capture paused — resume Live Capture to record incoming webhooks.[/]");
        return;
    }

    var (route, eventName) = sampleRoutes[RandomNumberGenerator.GetInt32(sampleRoutes.Length)];
    var latency = isFailure ? RandomNumberGenerator.GetInt32(180, 650) : RandomNumberGenerator.GetInt32(18, 120);
    var statusMarkup = isFailure ? "[bold red]500 ERR[/]" : "[bold green]200 OK [/]";
    var statusText = isFailure ? "500 Internal Server Error" : "200 OK";
    var timestamp = DateTime.Now.ToString("HH:mm:ss");
    var eventId = $"evt_{Guid.NewGuid():N}"[..14];

    totalEvents.Value++;
    if (isFailure)
    {
        failureCount.Value++;
    }
    else
    {
        successCount.Value++;
    }

    sparkline.Values.Add(latency);
    if (sparkline.Values.Count > 32)
    {
        sparkline.Values.RemoveAt(0);
    }

    logControl.FollowTail = followTail.Value;
    logControl.AppendMarkupLine($"[dim]{timestamp}[/] {statusMarkup} [cyan]POST[/] {route} [dim]({latency} ms)[/]");

    lastEventSummary.Value = $"POST {route}  •  {statusText}  •  {latency} ms";
    latestPayload.Value =
        $$"""
        Headers:
          X-SkillBridge-Event: {{eventName}}
          X-Signature-Verified: {{verifySignatures.Value}}
          Content-Type: application/json

        Body:
        {
          "eventId": "{{eventId}}",
          "route": "{{route}}",
          "status": "{{statusText}}",
          "latencyMs": {{latency}},
          "timestamp": "{{DateTime.UtcNow:O}}"
        }
        """;
}

void ClearStream()
{
    logControl.Clear();
    totalEvents.Value = 0;
    successCount.Value = 0;
    failureCount.Value = 0;
    sparkline.Values.Clear();
    sparkline.Values.Add(0);
    lastEventSummary.Value = "Stream cleared — awaiting incoming webhooks...";
    latestPayload.Value = "No webhook selected yet. Trigger a sample event from the Overview tab.";
}

var overviewTab = new VStack(
    new Group()
        .TopLeftText(new Markup("[bold cyan]Welcome to SkillBridge Webhook Debugger[/]"))
        .TopRightText(new Markup("[dim]Preview Landing Page[/]"))
        .Padding(1)
        .Content(
            new VStack(
                new Markup("Inspect, replay, and debug incoming & outgoing webhooks across [bold]SkillBridge[/] services in real time."),
                new Markup(() => $"[dim]API Target:[/] [cyan]{apiEndpoint}[/]   [dim]·   RabbitMQ:[/] [green]{rabbitEndpoint}[/]")
            ).Spacing(1)),

    new HStack(
        new Group()
            .TopLeftText(new Markup("[bold]Live Metrics[/]"))
            .Padding(1)
            .Content(
                new VStack(
                    new Markup(() => $"[bold white]Total Events:[/]  [cyan]{totalEvents.Value}[/]"),
                    new Markup(() => $"[bold white]2xx Success:[/]   [green]{successCount.Value}[/]"),
                    new Markup(() => $"[bold white]5xx Failures:[/]  [red]{failureCount.Value}[/]"),
                    new Markup("[dim]Delivery Latency (ms):[/]"),
                    sparkline
                ).Spacing(0)),

        new Group()
            .TopLeftText(new Markup("[bold]Debugger Controls[/]"))
            .Padding(1)
            .Content(
                new VStack(
                    new HStack(
                        new Switch(new TextBlock("Live Capture")).IsOn(isCapturing),
                        new Switch(new TextBlock("Verify HMAC")).IsOn(verifySignatures),
                        new Switch(new TextBlock("Follow Tail")).IsOn(followTail)
                    ).Spacing(2),
                    new HStack(
                        new Button(new TextBlock("Simulate 200 Webhook")).Click(() => SimulateWebhook(false)),
                        new Button(new TextBlock("Simulate 500 Failure")).Click(() => SimulateWebhook(true)),
                        new Button(new TextBlock("Clear Stream")).Click(ClearStream),
                        new Button(new TextBlock("Quit")).Click(() => exitRequested.Value = true)
                    ).Spacing(1),
                    new Markup(() => $"[dim]Latest:[/] {lastEventSummary.Value}")
                ).Spacing(1))
    ).Spacing(1)
).Spacing(1);

var streamTab = new HSplitter(
    new Group()
        .TopLeftText(new Markup("[bold cyan]Incoming Webhook Stream[/]"))
        .TopRightText(new Markup(() => $"[dim]{totalEvents.Value} events[/]"))
        .Padding(1)
        .Content(logControl),
    new Group()
        .TopLeftText(new Markup("[bold yellow]Latest Payload Inspector[/]"))
        .Padding(1)
        .Content(new TextBlock(() => latestPayload.Value))
);

var endpointsTab = new VStack(
    new Group()
        .TopLeftText(new Markup("[bold cyan]Planned Webhook Endpoints[/]"))
        .Padding(1)
        .Content(
            new VStack(
                new Markup("[bold green]POST[/] [white]/webhooks/telegram[/]      [dim]Telegram Bot updates & command callbacks[/]"),
                new Markup("[bold green]POST[/] [white]/webhooks/identity[/]      [dim]Keycloak realm & user lifecycle events[/]"),
                new Markup("[bold green]POST[/] [white]/webhooks/notifications[/] [dim]Outbound delivery & retry receipts[/]")
            ).Spacing(1)),
    new Group()
        .TopLeftText(new Markup("[bold]Aspire Environment[/]"))
        .Padding(1)
        .Content(
            new VStack(
                new Markup($"[dim]skillbridge-api :[/] {apiEndpoint}"),
                new Markup($"[dim]rabbitmq        :[/] {rabbitEndpoint}")
            ).Spacing(0))
).Spacing(1);

var tabs = new TabControl(
    new TabPage(new TextBlock("Overview"), overviewTab),
    new TabPage(new TextBlock("Webhook Stream"), streamTab),
    new TabPage(new TextBlock("Endpoints"), endpointsTab)
);

var root = new DockLayout()
    .Top(
        new Header(
            new Markup("[bold cyan]⚡ SkillBridge[/] [dim]Webhook Debugger TUI[/]"),
            new Markup(() => isCapturing.Value ? "[bold green]● LISTENING[/]" : "[bold yellow]● PAUSED[/]"),
            new Markup("[dim]XenoAtom.Terminal.UI[/]")
        ))
    .Content(tabs)
    .Bottom(
        new Footer(
            new Markup("[dim]Tab[/] Switch Focus  [dim]·[/]  [dim]Space/Enter[/] Activate  [dim]·[/]  [dim]Click[/] Tabs & Buttons"),
            null,
            new Markup(() => $"[dim]Events:[/] [cyan]{totalEvents.Value}[/]  [dim]|[/]  [dim]Ctrl+C to exit[/]")
        ));

await Terminal.RunAsync(
    root,
    onUpdate: () => exitRequested.Value ? TerminalLoopResult.Stop : TerminalLoopResult.Continue
);
