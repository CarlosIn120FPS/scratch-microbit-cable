// ScratchCable: usa la micro:bit en Scratch por cable USB, sin Bluetooth.
// Se hace pasar por Scratch Link (ws://127.0.0.1:20111/scratch/ble) y traduce
// lo que Scratch pide por BLE a mensajes de texto por el puerto serie USB de la micro:bit
// (que lleva scratch-cable-microbit.hex). No necesita instalar nada ni permisos de administrador:
// solo .NET Framework 4, que ya viene con Windows 10 y 11.
// Compilar: build.cmd (usa el csc de .NET Framework que trae Windows).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

static class Program
{
    public const int Puerto = 20111;
    public const string Version = "1.2";
    static readonly object logLock = new object();
    static StreamWriter fichero;
    static long bytesFichero;
    public static string RutaLog;

    // Mensaje en pantalla y en el fichero de registro
    public static void Log(string msg)
    {
        lock (logLock)
        {
            Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
            EscribirFichero(msg);
        }
    }

    // Solo al fichero (detalle para diagnosticar)
    public static void Diag(string msg)
    {
        lock (logLock) { EscribirFichero(msg); }
    }

    static void EscribirFichero(string msg)
    {
        if (fichero == null || bytesFichero > 20000000) return; // tope de 20 MB
        try
        {
            string l = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg;
            fichero.WriteLine(l);
            bytesFichero += l.Length + 2;
        }
        catch { }
    }

    static void AbrirFichero()
    {
        string[] carpetas = { AppDomain.CurrentDomain.BaseDirectory, Path.GetTempPath() };
        foreach (string c in carpetas)
        {
            try
            {
                string ruta = Path.Combine(c, "ScratchCable-log.txt");
                fichero = new StreamWriter(ruta, true, new UTF8Encoding(false));
                fichero.AutoFlush = true;
                RutaLog = ruta;
                return;
            }
            catch { }
        }
    }

    static string Sistema()
    {
        string so = Environment.OSVersion.ToString();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem"))
                foreach (ManagementObject o in s.Get()) so = o["Caption"] + " " + o["Version"];
        }
        catch { }
        return so + ", " + Environment.ProcessorCount + " hilos, .NET " + Environment.Version;
    }

    static int Main()
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try { Console.Title = "Scratch micro:bit por cable"; } catch { }
        AbrirFichero();
        Console.WriteLine("==============================================");
        Console.WriteLine("  Scratch + micro:bit por cable USB  (v" + Version + ")");
        Console.WriteLine("==============================================");
        Console.WriteLine("Deja esta ventana abierta mientras usas Scratch.");
        Console.WriteLine("En Scratch: extension micro:bit -> Conectar.");
        if (RutaLog != null) Console.WriteLine("Registro: " + RutaLog);
        Console.WriteLine();
        Diag("===== ScratchCable v" + Version + " arranca. " + Sistema());

        TcpListener servidor = new TcpListener(IPAddress.Loopback, Puerto);
        try
        {
            servidor.Start();
        }
        catch (SocketException)
        {
            Console.WriteLine("ERROR: el puerto " + Puerto + " ya esta en uso.");
            Console.WriteLine("Seguramente Scratch Link (Bluetooth) u otra copia de este programa esta abierta.");
            Console.WriteLine("Cierrala (icono junto al reloj -> Salir) y vuelve a abrir este programa.");
            Console.WriteLine();
            Console.WriteLine("Pulsa una tecla para salir.");
            try { Console.ReadKey(true); } catch { }
            return 1;
        }

        List<string> placas = Microbits.Buscar();
        if (placas.Count == 0)
            Log("No veo ninguna micro:bit todavia. Conectala por USB (puedes hacerlo ahora).");
        else
            Log("micro:bit encontrada en " + string.Join(", ", placas.ToArray()) + ".");
        Log("Esperando a Scratch...");

        while (true)
        {
            TcpClient cliente = servidor.AcceptTcpClient();
            Thread t = new Thread(delegate () { new Sesion(cliente).Ejecutar(); });
            t.IsBackground = true;
            t.Start();
        }
    }
}

static class Microbits
{
    // Puertos COM de las micro:bit conectadas (USB VID 0D28 / PID 0204, interfaz DAPLink).
    public static List<string> Buscar()
    {
        List<string> res = new List<string>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_0D28&PID_0204%'"))
            {
                foreach (ManagementObject o in s.Get())
                {
                    string nombre = Convert.ToString(o["Name"]);
                    Match m = Regex.Match(nombre ?? "", @"\((COM\d+)\)");
                    if (m.Success && !res.Contains(m.Groups[1].Value)) res.Add(m.Groups[1].Value);
                }
            }
        }
        catch (Exception e)
        {
            Program.Log("Aviso: no pude consultar los dispositivos USB (" + e.Message + ").");
        }
        res.Sort();
        return res;
    }
}

class Sesion
{
    const string ServicioId = "61445"; // 0xF005, servicio micro:bit de Scratch
    const string CaracRx = "5261da01-fa7e-42ab-850b-7c80220097cc"; // micro:bit -> Scratch
    const string CaracTx = "5261da02-fa7e-42ab-850b-7c80220097cc"; // Scratch -> micro:bit

    readonly TcpClient cliente;
    NetworkStream red;
    readonly object envioLock = new object();
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    volatile bool abierta = true;
    volatile bool buscando = false;
    volatile bool notificar = false;
    SerialPort serie;
    string puertoCom;
    volatile byte[] ultimo = new byte[10];
    volatile int ultimoDatoTick;

    // ---- diagnostico ----
    static int contadorSesiones = 0;
    readonly int idSesion = Interlocked.Increment(ref contadorSesiones);
    string motivo = "desconocido";
    int cLineas, cOtras, cEnviados, cDeScratch, maxHuecoSerie, maxEnvioMs, cEnviosLentos;
    int ultimaLineaTick;

    void D(string msg) { Program.Diag("[s" + idSesion + "] " + msg); }

    public Sesion(TcpClient c) { cliente = c; }

    public void Ejecutar()
    {
        try
        {
            cliente.NoDelay = true;
            red = cliente.GetStream();
            string ruta;
            if (!Handshake(out ruta)) return;
            if (ruta != "/scratch/ble")
            {
                // Scratch tambien prueba /scratch/bt (EV3...): no lo atendemos.
                Cerrar();
                return;
            }
            Program.Log("Scratch se ha conectado al puente.");
            Thread st = new Thread(BucleEstadisticas);
            st.IsBackground = true;
            st.Start();
            while (abierta)
            {
                string texto = LeerMensaje();
                if (texto == null) { if (motivo == "desconocido") motivo = "Scratch cerro la conexion"; break; }
                Procesar(texto);
            }
        }
        catch (IOException e) { if (motivo == "desconocido") motivo = "conexion con Scratch cortada: " + e.Message; }
        catch (ObjectDisposedException) { if (motivo == "desconocido") motivo = "conexion cerrada por el puente"; }
        catch (Exception e) { motivo = "error: " + e; Program.Log("Error en la sesion: " + e.Message); }
        finally
        {
            abierta = false;
            CerrarSerie();
            try { cliente.Close(); } catch { }
            D("FIN de sesion. Motivo: " + motivo);
            if (puertoCom != null) Program.Log("Scratch se ha desconectado de la micro:bit (" + puertoCom + "). Motivo: " + motivo + ".");
        }
    }

    // ---------- WebSocket (RFC 6455, lo minimo) ----------

    bool Handshake(out string ruta)
    {
        ruta = null;
        StringBuilder sb = new StringBuilder();
        int b;
        while ((b = red.ReadByte()) != -1)
        {
            sb.Append((char)b);
            if (sb.Length > 16384) return false;
            if (sb.Length >= 4 && sb.ToString(sb.Length - 4, 4) == "\r\n\r\n") break;
        }
        string[] lineas = sb.ToString().Split(new string[] { "\r\n" }, StringSplitOptions.None);
        string[] primera = lineas[0].Split(' ');
        if (primera.Length < 2) return false;
        ruta = primera[1];
        string clave = null;
        foreach (string l in lineas)
        {
            int i = l.IndexOf(':');
            if (i > 0 && l.Substring(0, i).Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                clave = l.Substring(i + 1).Trim();
            if (i > 0)
            {
                string n = l.Substring(0, i).Trim().ToLowerInvariant();
                if (n == "origin" || n == "user-agent") D("conexion " + ruta + "  " + l);
            }
        }
        if (clave == null)
        {
            byte[] r = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            red.Write(r, 0, r.Length);
            return false;
        }
        string acepta;
        using (SHA1 sha = SHA1.Create())
            acepta = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(clave + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        byte[] resp = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + acepta + "\r\n\r\n");
        red.Write(resp, 0, resp.Length);
        return true;
    }

    byte[] LeerExacto(long n)
    {
        byte[] buf = new byte[n];
        int leidos = 0;
        while (leidos < n)
        {
            int r = red.Read(buf, leidos, (int)(n - leidos));
            if (r <= 0) throw new IOException("conexion cerrada");
            leidos += r;
        }
        return buf;
    }

    string LeerMensaje()
    {
        MemoryStream mensaje = new MemoryStream();
        while (true)
        {
            byte[] h = LeerExacto(2);
            bool fin = (h[0] & 0x80) != 0;
            int op = h[0] & 0x0F;
            bool conMascara = (h[1] & 0x80) != 0;
            long len = h[1] & 0x7F;
            if (len == 126) { byte[] e = LeerExacto(2); len = (e[0] << 8) | e[1]; }
            else if (len == 127)
            {
                byte[] e = LeerExacto(8); len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | e[i];
            }
            if (len > 1048576) return null;
            byte[] mascara = conMascara ? LeerExacto(4) : null;
            byte[] datos = LeerExacto(len);
            if (conMascara) for (int i = 0; i < datos.Length; i++) datos[i] ^= mascara[i % 4];

            if (op == 8) { EnviarTrama(0x8, new byte[0]); return null; }   // cierre
            if (op == 9) { EnviarTrama(0xA, datos); continue; }            // ping -> pong
            if (op == 0xA) continue;                                       // pong
            mensaje.Write(datos, 0, datos.Length);
            if (fin) return Encoding.UTF8.GetString(mensaje.ToArray());
        }
    }

    void EnviarTrama(int op, byte[] datos)
    {
        lock (envioLock)
        {
            MemoryStream m = new MemoryStream();
            m.WriteByte((byte)(0x80 | op));
            if (datos.Length < 126) m.WriteByte((byte)datos.Length);
            else if (datos.Length < 65536) { m.WriteByte(126); m.WriteByte((byte)(datos.Length >> 8)); m.WriteByte((byte)datos.Length); }
            else
            {
                m.WriteByte(127);
                for (int i = 7; i >= 0; i--) m.WriteByte((byte)((long)datos.Length >> (8 * i)));
            }
            m.Write(datos, 0, datos.Length);
            byte[] todo = m.ToArray();
            red.Write(todo, 0, todo.Length);
        }
    }

    void Enviar(Dictionary<string, object> msg)
    {
        if (!abierta) return;
        int t0 = Environment.TickCount;
        try { EnviarTrama(0x1, Encoding.UTF8.GetBytes(json.Serialize(msg))); }
        catch (Exception e)
        {
            if (motivo == "desconocido") motivo = "no se pudo enviar a Scratch: " + e.Message;
            abierta = false; try { cliente.Close(); } catch { }
            return;
        }
        int ms = Environment.TickCount - t0;
        if (ms > maxEnvioMs) maxEnvioMs = ms;
        if (ms > 100) { cEnviosLentos++; D("envio a Scratch lento: " + ms + " ms"); }
    }

    void Cerrar()
    {
        abierta = false;
        try { EnviarTrama(0x8, new byte[0]); } catch { }
        try { cliente.Close(); } catch { }
    }

    // ---------- JSON-RPC de Scratch Link (BLE) ----------

    void Responder(object id, object resultado)
    {
        if (id == null) return;
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["jsonrpc"] = "2.0"; r["id"] = id; r["result"] = resultado;
        Enviar(r);
    }

    void ResponderError(object id, string texto)
    {
        if (id == null) return;
        Dictionary<string, object> err = new Dictionary<string, object>();
        err["code"] = -32603; err["message"] = texto;
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["jsonrpc"] = "2.0"; r["id"] = id; r["error"] = err;
        Enviar(r);
    }

    void Notificar(string metodo, Dictionary<string, object> p)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["jsonrpc"] = "2.0"; r["method"] = metodo; r["params"] = p;
        Enviar(r);
    }

    void Procesar(string texto)
    {
        Dictionary<string, object> msg;
        try { msg = json.Deserialize<Dictionary<string, object>>(texto); }
        catch { return; }
        if (msg == null || !msg.ContainsKey("method")) return; // respuestas de Scratch: no esperamos ninguna
        string metodo = Convert.ToString(msg["method"]);
        Interlocked.Increment(ref cDeScratch);
        if (metodo != "write") D("de Scratch: " + metodo + " " + (texto.Length > 300 ? texto.Substring(0, 300) : texto));
        object id = msg.ContainsKey("id") ? msg["id"] : null;
        Dictionary<string, object> p = (msg.ContainsKey("params") ? msg["params"] : null) as Dictionary<string, object>;
        if (p == null) p = new Dictionary<string, object>();

        switch (metodo)
        {
            case "discover":
                Responder(id, null);
                if (!buscando)
                {
                    buscando = true;
                    Thread t = new Thread(BucleBusqueda);
                    t.IsBackground = true;
                    t.Start();
                }
                break;

            case "connect":
                buscando = false;
                string com = Convert.ToString(p.ContainsKey("peripheralId") ? p["peripheralId"] : "");
                string error = AbrirSerie(com);
                if (error == null) Responder(id, null); else ResponderError(id, error);
                break;

            case "read":
                if (p.ContainsKey("startNotifications") && Convert.ToBoolean(p["startNotifications"])) notificar = true;
                Dictionary<string, object> lectura = new Dictionary<string, object>();
                lectura["message"] = Convert.ToBase64String(ultimo);
                lectura["encoding"] = "base64";
                Responder(id, lectura);
                break;

            case "startNotifications":
                notificar = true;
                Responder(id, null);
                break;

            case "stopNotifications":
                notificar = false;
                Responder(id, null);
                break;

            case "write":
                byte[] datos;
                try { datos = Convert.FromBase64String(Convert.ToString(p["message"])); }
                catch { ResponderError(id, "mensaje no valido"); break; }
                if (EscribirSerie(datos)) Responder(id, datos.Length);
                else ResponderError(id, "la micro:bit no responde");
                break;

            case "getServices":
                Responder(id, new object[] { ServicioId });
                break;

            default:
                Responder(id, null);
                break;
        }
    }

    void BucleBusqueda()
    {
        HashSet<string> anunciadas = new HashSet<string>();
        bool avisado = false;
        while (abierta && buscando)
        {
            List<string> placas = Microbits.Buscar();
            foreach (string com in placas)
            {
                if (anunciadas.Contains(com)) continue;
                anunciadas.Add(com);
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["peripheralId"] = com;
                d["name"] = "micro:bit por cable (" + com + ")";
                d["rssi"] = -30;
                Notificar("didDiscoverPeripheral", d);
                Program.Log("Ofrezco a Scratch la micro:bit de " + com + ".");
            }
            if (placas.Count == 0 && !avisado)
            {
                Program.Log("Scratch busca micro:bit, pero no hay ninguna conectada por USB.");
                avisado = true;
            }
            Thread.Sleep(1000);
        }
    }

    // ---------- Puerto serie ----------

    string AbrirSerie(string com)
    {
        CerrarSerie();
        if (!Regex.IsMatch(com ?? "", @"^COM\d+$")) return "puerto no valido";
        try
        {
            SerialPort s = new SerialPort(com, 115200, Parity.None, 8, StopBits.One);
            s.NewLine = "\n";
            s.Encoding = Encoding.ASCII;
            s.DtrEnable = true;
            s.ReadTimeout = 500;
            s.WriteTimeout = 1000;
            s.Open();
            s.DiscardInBuffer();
            serie = s;
            puertoCom = com;
            ultimoDatoTick = Environment.TickCount;
            Thread t = new Thread(BucleLectura);
            t.IsBackground = true;
            t.Start();
            Thread e = new Thread(BucleEnvio);
            e.IsBackground = true;
            e.Start();
            Program.Log("Conectada la micro:bit de " + com + ". Ya puedes usarla en Scratch.");
            return null;
        }
        catch (Exception e)
        {
            Program.Log("No puedo abrir " + com + ": " + e.Message);
            Program.Log("Si otro programa (MakeCode, otra pestana de Scratch...) la esta usando, cierralo.");
            return "no puedo abrir " + com;
        }
    }

    void CerrarSerie()
    {
        SerialPort s = serie;
        serie = null;
        if (s != null) { try { s.Close(); } catch { } }
    }

    bool EscribirSerie(byte[] datos)
    {
        SerialPort s = serie;
        if (s == null) return false;
        StringBuilder sb = new StringBuilder("W", 1 + datos.Length * 2);
        foreach (byte b in datos) sb.Append(b.ToString("x2"));
        try { lock (s) { s.Write(sb.ToString() + "\n"); } return true; }
        catch { return false; }
    }

    void BucleLectura()
    {
        SerialPort s = serie;
        int silencio = 0;
        bool avisoFirmware = false;
        while (abierta && s != null && s == serie)
        {
            string linea;
            try { linea = s.ReadLine().Trim(); }
            catch (TimeoutException)
            {
                silencio += 500;
                if (silencio % 1000 == 0) D("sin datos de la placa desde hace " + silencio + " ms");
                if (silencio >= 3000 && !avisoFirmware)
                {
                    Program.Log("La micro:bit de " + puertoCom + " no manda datos. Graba en ella scratch-cable-microbit.hex.");
                    avisoFirmware = true;
                }
                continue;
            }
            catch (Exception ex)
            {
                D("excepcion leyendo el puerto serie: " + ex.GetType().Name + ": " + ex.Message);
                if (abierta && s == serie)
                {
                    motivo = "error en el puerto serie (cable o placa)";
                    Program.Log("Se ha desconectado el cable de la micro:bit (" + puertoCom + ").");
                    Cerrar();
                }
                return;
            }
            int ahoraL = Environment.TickCount;
            if (ultimaLineaTick != 0 && ahoraL - ultimaLineaTick > maxHuecoSerie) maxHuecoSerie = ahoraL - ultimaLineaTick;
            ultimaLineaTick = ahoraL;
            if (linea.Length != 21 || linea[0] != 'S')
            {
                cOtras++;
                if (linea.Length > 0) D("la placa dice: " + (linea.Length > 200 ? linea.Substring(0, 200) : linea));
                continue;
            }
            Interlocked.Increment(ref cLineas);
            byte[] datos = new byte[10];
            bool ok = true;
            for (int i = 0; i < 10; i++)
            {
                if (!byte.TryParse(linea.Substring(1 + i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out datos[i])) { ok = false; break; }
            }
            if (!ok) continue;
            silencio = 0;
            avisoFirmware = false;
            ultimo = datos;                       // solo se guarda el mas reciente: nunca hay cola
            ultimoDatoTick = Environment.TickCount;
        }
    }

    // Manda a Scratch solo el dato mas reciente, como mucho cada 50 ms y solo si ha cambiado
    // (mas un latido cada segundo para que Scratch no de la conexion por perdida, que la corta
    // si pasa 4,5 s sin datos). Asi un PC lento no acumula datos viejos (retraso) ni se satura.
    void BucleEnvio()
    {
        SerialPort s = serie;
        byte[] enviado = null;
        int ultimoEnvioTick = 0;
        while (abierta && s != null && s == serie)
        {
            Thread.Sleep(50);
            if (!notificar) continue;
            byte[] actual = ultimo;
            int ahora = Environment.TickCount;
            if (ahora - ultimoDatoTick > 2500) continue; // la placa no manda: que Scratch lo note
            bool cambiado = enviado == null || !IgualBytes(actual, enviado);
            if (!cambiado && ahora - ultimoEnvioTick < 1000) continue;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["serviceId"] = 61445;
            d["characteristicId"] = CaracRx;
            d["message"] = Convert.ToBase64String(actual);
            d["encoding"] = "base64";
            Notificar("characteristicDidChange", d);
            enviado = actual;
            Interlocked.Increment(ref cEnviados);
            ultimoEnvioTick = ahora;
        }
    }

    // Cada 2 s, un resumen en el fichero de registro
    void BucleEstadisticas()
    {
        while (abierta)
        {
            Thread.Sleep(2000);
            byte[] u = ultimo;
            D(string.Format("cada 2 s: placa->puente {0} lineas (+{1} otras), puente->Scratch {2}, de Scratch {3}, mayor hueco serie {4} ms, envio mas lento {5} ms ({6} lentos), ultimo dato {7}, conectado a {8}",
                Interlocked.Exchange(ref cLineas, 0), cOtras, Interlocked.Exchange(ref cEnviados, 0), Interlocked.Exchange(ref cDeScratch, 0),
                maxHuecoSerie, maxEnvioMs, cEnviosLentos, BitConverter.ToString(u), puertoCom ?? "-"));
            cOtras = 0; maxHuecoSerie = 0; maxEnvioMs = 0; cEnviosLentos = 0;
        }
    }

    static bool IgualBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
