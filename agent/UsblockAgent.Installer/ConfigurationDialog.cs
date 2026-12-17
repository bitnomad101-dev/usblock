using System;
using System.Drawing;
using System.Windows.Forms;
using WixSharp;
using WixSharp.UI.Forms;

public class ConfigurationDialog : ManagedForm
{
    private TextBox _serverUrl;
    private TextBox _enrollToken;
    private TextBox _heartbeat;
    private Label _error;

    public ConfigurationDialog()
    {
        BuildUi();
    }

    void BuildUi()
    {
        Text = "Configuración de usblock";
        Size = new Size(500, 360);
        StartPosition = FormStartPosition.CenterParent;

        var title = new Label
        {
            Text = "Configuración del agente",
            Font = new Font("Segoe UI", 12, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(20, 20)
        };

        var subtitle = new Label
        {
            Text = "Ingresa los parámetros de conexión del agente usblock.",
            AutoSize = true,
            Location = new Point(20, 50),
            MaximumSize = new Size(440, 0)
        };

        var lblServer = new Label { Text = "URL del servidor (SERVER_URL):", AutoSize = true, Location = new Point(20, 90) };
        _serverUrl = new TextBox { Name = "SERVER_URL", Location = new Point(20, 112), Width = 430, Text = "http://localhost:8000" };

        var lblToken = new Label { Text = "Token de enrolamiento (ENROLL_TOKEN):", AutoSize = true, Location = new Point(20, 145) };
        _enrollToken = new TextBox { Name = "ENROLL_TOKEN", Location = new Point(20, 167), Width = 430, Text = "change-this-enroll-token" };

        var lblHb = new Label { Text = "Intervalo heartbeat en segundos (HEARTBEAT_SECONDS):", AutoSize = true, Location = new Point(20, 200) };
        _heartbeat = new TextBox { Name = "HEARTBEAT_SECONDS", Location = new Point(20, 222), Width = 120, Text = "60" };

        _error = new Label
        {
            Text = "",
            AutoSize = true,
            ForeColor = Color.Firebrick,
            Location = new Point(20, 255),
            MaximumSize = new Size(440, 0)
        };

        var back = new Button { Text = "Atrás", Location = new Point(260, 285), Size = new Size(90, 30) };
        back.Click += (s, e) => Shell.GoPrev();

        var next = new Button { Text = "Siguiente", Location = new Point(360, 285), Size = new Size(90, 30) };
        next.Click += Next_Click;

        var cancel = new Button { Text = "Cancelar", Location = new Point(20, 285), Size = new Size(90, 30) };
        cancel.Click += (s, e) => Shell.Cancel();

        Controls.AddRange(new Control[] { title, subtitle, lblServer, _serverUrl, lblToken, _enrollToken, lblHb, _heartbeat, _error, back, next, cancel });
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Load existing values (supports silent / previous values)
        TrySet(_serverUrl, "SERVER_URL");
        TrySet(_enrollToken, "ENROLL_TOKEN");
        TrySet(_heartbeat, "HEARTBEAT_SECONDS");
    }

    void TrySet(TextBox box, string property)
    {
        try
        {
            var val = session[property];
            if (!string.IsNullOrWhiteSpace(val))
                box.Text = val;
        }
        catch
        {
            // ignore if session not available
        }
    }

    void Next_Click(object sender, EventArgs e)
    {
        var url = _serverUrl.Text.Trim();
        var token = _enrollToken.Text.Trim();
        var hbText = _heartbeat.Text.Trim();

        if (string.IsNullOrWhiteSpace(url) ||
            !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            _error.Text = "Ingresa una URL válida (http:// o https://).";
            return;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            _error.Text = "El token de enrolamiento es obligatorio.";
            return;
        }

        if (!int.TryParse(hbText, out var hb) || hb <= 0)
        {
            _error.Text = "HEARTBEAT_SECONDS debe ser un número entero mayor a 0.";
            return;
        }

        session["SERVER_URL"] = url;
        session["ENROLL_TOKEN"] = token;
        session["HEARTBEAT_SECONDS"] = hb.ToString();

        Shell.GoNext();
    }
}
