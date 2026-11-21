using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Apoapsis.Game.Net;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Multijoueur : page du menu (héberger, rejoindre par IP) et fenêtre en jeu (F4)
/// avec les joueurs et le chat.
/// </summary>
public static class MultiplayerUi
{
    public static bool Open;

    private static readonly ImInputString PlayerName = new(32);
    private static readonly ImInputString Address = new(64);
    private static readonly ImInputString RelayAddress = new(64);
    private static readonly ImInputString Message = new(200);
    private static int _port = Multiplayer.DefaultPort;
    private static string _error = "";
    private static bool _initialized;

    private static void Init()
    {
        if (_initialized)
            return;
        _initialized = true;
        PlayerName.SetValue(Environment.UserName.Length > 0 ? Environment.UserName : "Pilote");
        Address.SetValue("127.0.0.1");
    }

    private static bool _toControl;

    /// <summary>Après « Rejoindre au centre de mission » : entrée dans la salle une fois accepté par l'hôte.</summary>
    public static void EnterControlWhenWelcomed(Apoapsis.Game.Game game)
    {
        if (!_toControl || game.Session is not { Connected: true })
            return;
        _toControl = false;
        MenuUi.FlightStarted = true;
        EditorUi.OpenMissionControl(game);
    }

    private static string Text(ImInputString s) => System.Text.Encoding.UTF8.GetString(s.ValueSpan).Trim();

    /// <summary>Adresses IPv4 locales à donner aux autres joueurs (réseau local).</summary>
    private static IEnumerable<string> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Contenu de la page « Multijoueur » du menu principal.</summary>
    public static void MenuPage(Apoapsis.Game.Game game, float left)
    {
        Init();
        ImGui.SetCursorPosX(left);
        ImGui.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "MULTIJOUEUR (COOP)"u8);

        if (game.Session is { } session)
        {
            ImGui.SetCursorPosX(left);
            ImGui.TextWrapped(session.Status);
            if (session.IsHost)
            {
                ImGui.SetCursorPosX(left);
                ImGui.TextDisabled($"À donner aux autres : {string.Join(", ", LocalAddresses().Select(a => $"{a}:{session.Port}"))}");
                ImGui.SetCursorPosX(left);
                ImGui.TextDisabled("Par Internet : ouvrir ce port TCP sur la box."u8);
            }
            ImGui.SetCursorPosX(left);
            ImGui.TextWrapped($"Joueurs : {string.Join(", ", session.Players.Select(p => p.Name))}");
            ImGui.SetCursorPosX(left);
            if (ImGui.Button("Quitter la session"u8, new float2(330f, 40f)))
            {
                session.Dispose();
                game.Session = null;
                game.Remote.Clear();
            }
            return;
        }

        ImGui.SetCursorPosX(left);
        ImGui.SetNextItemWidth(330f);
        if (ImGui.InputTextWithHint("##joueur"u8, "Nom du joueur"u8, PlayerName.Buffer, ImGuiInputTextFlags.None))
            PlayerName.EvaluateLength();

        ImGui.SetCursorPosX(left);
        ImGui.SetNextItemWidth(160f);
        ImGui.InputInt("Port"u8, ref _port);
        _port = Math.Clamp(_port, 1024, 65535);
        ImGui.SetCursorPosX(left);
        if (ImGui.Button("Héberger une partie"u8, new float2(330f, 40f)))
        {
            try
            {
                game.Session = Multiplayer.Host(Text(PlayerName), _port);
                _error = "";
            }
            catch (Exception e)
            {
                _error = $"Impossible d'héberger : {e.Message}";
            }
        }

        // Par Internet sans ouvrir de port : un relais (Apoapsis.Editor --relais sur un VPS).
        ImGui.SetCursorPosX(left);
        ImGui.SetNextItemWidth(330f);
        if (ImGui.InputTextWithHint("##relais"u8, "Relais (adresse[:port]) pour jouer par Internet"u8, RelayAddress.Buffer, ImGuiInputTextFlags.None))
            RelayAddress.EvaluateLength();
        ImGui.SetCursorPosX(left);
        if (ImGui.Button("Héberger via le relais"u8, new float2(330f, 32f)) && Text(RelayAddress).Length > 0)
        {
            try
            {
                game.Session = Multiplayer.HostViaRelay(Text(PlayerName), Text(RelayAddress));
                _error = "";
            }
            catch (Exception e)
            {
                _error = $"Relais injoignable : {e.Message}";
            }
        }

        ImGui.SetCursorPosX(left);
        ImGui.SetNextItemWidth(330f);
        if (ImGui.InputTextWithHint("##adresse"u8, "IP de l'hôte, ou CODE@relais"u8, Address.Buffer, ImGuiInputTextFlags.None))
            Address.EvaluateLength();
        ImGui.SetCursorPosX(left);
        var join = ImGui.Button("Rejoindre"u8, new float2(330f, 40f));
        ImGui.SetCursorPosX(left);
        // Rejoindre comme contrôleur : connexion, puis directement dans la salle de contrôle.
        if (ImGui.Button("Rejoindre au centre de mission"u8, new float2(330f, 40f)))
            (join, _toControl) = (true, true);
        if (join)
        {
            try
            {
                game.Session = Multiplayer.Join(Text(PlayerName), Text(Address), _port);
                _error = "";
            }
            catch (Exception e)
            {
                _error = $"Connexion impossible : {e.Message}";
            }
        }
        if (_error.Length > 0)
        {
            ImGui.SetCursorPosX(left);
            ImGui.TextColored(new float4(1f, 0.45f, 0.35f, 1f), _error);
        }
        ImGui.SetCursorPosX(left);
        ImGui.TextDisabled("Même univers, chacun pilote ses vaisseaux ; l'accéléré"u8);
        ImGui.SetCursorPosX(left);
        ImGui.TextDisabled("suit le joueur le plus lent. F4 : joueurs et chat."u8);
    }

    /// <summary>Fenêtre en jeu (F4) : joueurs, leurs vaisseaux, chat.</summary>
    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open || game.Session is not { } session)
            return;
        ImGui.SetNextWindowSize(new float2(380f, 320f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Multijoueur (F4)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Vol).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        if (game.Session is not { } session)
        {
            ImGui.TextDisabled("Pas de partie en réseau : menu → Multijoueur (héberger ou rejoindre)."u8);
            return;
        }
        Init();
        ImGui.TextDisabled(session.Status);
        foreach (var p in session.Players)
            ImGui.TextWrapped($"{p.Name,-14} {p.Vessel}{(p.Body.Length > 0 ? $"  ({p.Body})" : "")}");
        if (game.IsPassenger)
        {
            ImGui.Separator();
            ImGui.TextWrapped($"Passager : {game.Vessel.Owner ?? "?"} pilote");
            if (ImGui.Button("Demander le désamarrage"u8))
                session.Request(game, "undock");
            Flow.Next("Demander les commandes"u8);
            if (ImGui.Button("Demander les commandes"u8))
                session.Request(game, "control");
        }
        ImGui.Separator();

        if (ImGui.BeginChild("##chat"u8, new float2(0f, -34f)))
        {
            foreach (var line in session.Chat)
            {
                if (line.From.Length == 0)
                    ImGui.TextDisabled($"{line.Time:HH:mm}  {line.Text}");
                else
                    ImGui.TextWrapped($"{line.Time:HH:mm}  {line.From} : {line.Text}");
            }
            if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 4f)
                ImGui.SetScrollHereY(1f);
        }
        ImGui.EndChild();

        ImGui.SetNextItemWidth(-80f);
        var send = ImGui.InputText("##message"u8, Message.Buffer, ImGuiInputTextFlags.EnterReturnsTrue);
        Message.EvaluateLength();
        ImGui.SameLine();
        if ((ImGui.Button("Envoyer"u8) || send) && Text(Message).Length > 0)
        {
            session.SendChat(game, Text(Message));
            Message.SetValue("");
        }
    }
}
