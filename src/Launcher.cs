using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;

namespace CrystalCoop
{
    // Arranca Crystal Project dentro de este proceso, aplica los parches de co-op
    // con Harmony y después llama al Main original del juego.
    internal static class Launcher
    {
        public const string SteamAppId = "1637730";

        [STAThread]
        private static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            // CrystalCoopOnline.exe usa su propio registro y configuración: no toca los de la versión sin conexión.
            string self = typeof(Launcher).Assembly.GetName().Name;
            Log.Init(Path.Combine(dir, self + ".log"));
            Log.Write("CrystalCoop " + typeof(Launcher).Assembly.GetName().Version + " iniciando en " + dir);

            // Si se lanza fuera de Steam, evita que Steam reinicie el .exe original (sin el mod).
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamAppId")))
            {
                Environment.SetEnvironmentVariable("SteamAppId", SteamAppId);
                Environment.SetEnvironmentVariable("SteamGameId", SteamAppId);
            }

            string gamePath = Path.Combine(dir, "Crystal Project.exe");
            if (!File.Exists(gamePath))
            {
                Log.Write("No encontré 'Crystal Project.exe'. CrystalCoop.exe tiene que estar en la carpeta del juego.");
                return 1;
            }

            Assembly game;
            try
            {
                game = Assembly.Load("Crystal Project");
            }
            catch (Exception e)
            {
                Log.Write("Assembly.Load falló, pruebo LoadFrom: " + e.Message);
                game = Assembly.LoadFrom(gamePath);
            }

            string ini = Path.Combine(dir, self + ".ini");
            if (!File.Exists(ini) && File.Exists(Path.Combine(dir, "CrystalCoop.ini"))) Config.Load(Path.Combine(dir, "CrystalCoop.ini"));
            Config.Load(ini);
            if (!OnlineDialog.Ask()) { Log.Write("Cancelado en la ventana de conexión."); return 0; }
            if (Config.Enabled)
            {
                try
                {
                    Coop.Install(game);
                    Log.Write("Parches de co-op aplicados.");
                    if (Online.As != Online.Role.Off) Coop.Connect(Config.Address, Config.Port);
                }
                catch (Exception e)
                {
                    Log.Write("Error aplicando parches.\n" + e);
                    // Con los parches a medias, el modo online podría escribir en los saves normales.
                    if (Online.As != Online.Role.Off) { OnlineDialog.Fail(e.Message); return 1; }
                }
            }
            else
            {
                Log.Write("Co-op desactivado en CrystalCoop.ini.");
            }

            MethodInfo main = game.GetType("Sang.Program", true)
                .GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            try
            {
                main.Invoke(null, null);
            }
            catch (TargetInvocationException e)
            {
                Log.Write("El juego terminó con un error:\n" + e.InnerException);
                return 2;
            }
            Online.Net?.Dispose();
            Log.Write("El juego se cerró normalmente.");
            return 0;
        }
    }

    internal static class Log
    {
        private static string _path;
        private static readonly object _lock = new object();

        public static void Init(string path)
        {
            _path = path;
            try { File.WriteAllText(_path, ""); } catch { }
        }

        public static void Write(string msg)
        {
            if (_path == null) return;
            lock (_lock)
            {
                try { File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine); }
                catch { }
            }
        }
    }

    internal static class Config
    {
        public static string Path;
        public static bool Enabled = true;
        // Control: "auto", "teclado", "1".."4" (mando XInput), "ninguno" (solo P2)
        public static string P1Control = "auto";
        public static string P2Control = "auto";
        // Reparto del grupo por nombre de personaje. Los que no figuran se reparten por posición.
        public static List<string> P1Members = new List<string>();
        public static List<string> P2Members = new List<string>();
        // Personaje que muestra cada jugador en el mapa (vacío = el primero suyo)
        public static string P1Map = "";
        public static string P2Map = "";
        public static float TetherDistance = 14f;
        // Online
        public static string Address = "";
        public static int Port = 47800;
        public static int InputDelay = 0; // 0 = según el ping
        private static bool _borrowed;    // el reparto y la distancia son los del anfitrión: no se guardan

        public static void SetShared(float tether, string p1, string p2)
        {
            _borrowed = true;
            TetherDistance = tether;
            P1Members = SplitNames(p1);
            P2Members = SplitNames(p2);
        }

        public static void Load(string path)
        {
            Path = path;
            if (!System.IO.File.Exists(path)) { Save(); return; }
            foreach (string raw in System.IO.File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();
                string low = val.ToLowerInvariant();
                switch (key)
                {
                    case "enabled": Enabled = low != "false" && low != "0"; break;
                    case "p2gamepad": P2Control = NormControl(low, true); break; // versiones viejas
                    case "p1control": P1Control = NormControl(low, false); break;
                    case "p2control": P2Control = NormControl(low, true); break;
                    case "p1members": P1Members = SplitNames(val); break;
                    case "p2members": P2Members = SplitNames(val); break;
                    case "p1map": P1Map = val; break;
                    case "p2map": P2Map = val; break;
                    case "address": Address = val; break;
                    case "port": if (int.TryParse(val, out int port) && port > 0 && port < 65536) Port = port; break;
                    case "inputdelay": if (int.TryParse(val, out int delay) && delay >= 0 && delay <= 30) InputDelay = delay; break;
                    case "tetherdistance":
                        if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d) && d > 2f)
                            TetherDistance = d;
                        break;
                }
            }
            Log.Write("Config: P1Control=" + P1Control + " P2Control=" + P2Control + " P1=" + string.Join("|", P1Members) + " P2=" + string.Join("|", P2Members) + " P1Map=" + P1Map + " P2Map=" + P2Map);
        }

        public static void Save()
        {
            if (Path == null || _borrowed) return;
            try
            {
                System.IO.File.WriteAllText(Path,
                    "; Configuración de CrystalCoop. Se cambia en el juego desde Menú de pausa > Co-op.\r\n" +
                    "Enabled=" + (Enabled ? "true" : "false") + "\r\n" +
                    "; Control: auto, teclado, 1, 2, 3, 4 (número de mando) o ninguno (solo P2).\r\n" +
                    "P1Control=" + P1Control + "\r\n" +
                    "P2Control=" + P2Control + "\r\n" +
                    "; Personajes de cada jugador (por nombre, separados por |). Cada jugador elige sus acciones en combate.\r\n" +
                    "P1Members=" + string.Join("|", P1Members) + "\r\n" +
                    "P2Members=" + string.Join("|", P2Members) + "\r\n" +
                    "; Personaje que se ve en el mapa para cada jugador (vacío = el primero suyo).\r\n" +
                    "P1Map=" + P1Map + "\r\n" +
                    "P2Map=" + P2Map + "\r\n" +
                    "; Distancia máxima (en bloques) antes de que el P2 vuelva al lado del P1.\r\n" +
                    "TetherDistance=" + TetherDistance.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n" +
                    "; Online: dirección del anfitrión, puerto UDP y demora de entradas en ticks (0 = según el ping).\r\n" +
                    "Address=" + Address + "\r\n" +
                    "Port=" + Port + "\r\n" +
                    "InputDelay=" + InputDelay + "\r\n");
            }
            catch (Exception e) { Log.Write("No pude guardar CrystalCoop.ini: " + e.Message); }
        }

        private static List<string> SplitNames(string v)
        {
            var list = new List<string>();
            foreach (string n in v.Split('|')) if (n.Trim().Length > 0) list.Add(n.Trim());
            return list;
        }

        private static string NormControl(string v, bool allowNone)
        {
            if (v == "keyboard") v = "teclado";
            if (v == "none") v = "ninguno";
            if (v == "auto" || v == "teclado" || v == "1" || v == "2" || v == "3" || v == "4") return v;
            if (v == "ninguno" && allowNone) return v;
            return "auto";
        }
    }
}
