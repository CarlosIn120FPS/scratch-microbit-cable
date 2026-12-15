// Puente Scratch Link BLE a USB. Compilar con build.cmd (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    const int Puerto = 20111;
    public const string Version = "1.3.1";
    public const string PlacaSimulada = "simulada";
    public static bool Simular { get; private set; }

    public static Thread Iniciar(ThreadStart tarea)
    {
        Thread hilo = new Thread(tarea);
        hilo.IsBackground = true;
        hilo.Start();
        return hilo;
    }

    static int Main(string[] args)
    {
        Simular = Array.IndexOf(args, "--simular") >= 0;
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        if (Array.IndexOf(args, "--diagnostico") >= 0)
        {
            // Utiliza la misma función que la tecla D, sin arrancar otro servidor.
            try { Console.WriteLine("Diagnóstico: " + Diagnostico.CrearZip(Diagnostico.BuscarLog())); return 0; }
            catch (Exception e) { Console.Error.WriteLine("No pude crear el diagnóstico: " + e.Message); return 1; }
        }

        string modoConsola = Diagnostico.DesactivarQuickEdit();
        Diagnostico.Iniciar();
        Diagnostico.Log("Scratch + micro:bit por cable USB (v" + Version + ")" + (Simular ? " | Modo simulado" : ""));
        Diagnostico.Log("Deja esta ventana abierta mientras usas Scratch.");
        Diagnostico.Log("En Scratch: extensión micro:bit → Conectar.");
        Diagnostico.Log("Registro: " + (Diagnostico.RutaLog ?? "no se pudo abrir un archivo de registro"));
        Diagnostico.Log("Todo se guarda solo en la carpeta 'registros'. Para mandarlo, copia la carpeta entera de ScratchCable.");
        Iniciar(delegate { Diagnostico.GuardarFicha("arranque"); });
        Diagnostico.Detalle(modoConsola);
        Diagnostico.Detalle("Sistema: " + Environment.OSVersion + ", .NET " + Environment.Version);

        TcpListener servidor = new TcpListener(IPAddress.Loopback, Puerto);
        try { servidor.Start(); }
        catch (SocketException e)
        {
            Diagnostico.Log("ERROR al escuchar en el puerto " + Puerto + " (" + e.SocketErrorCode + "): " + e.Message);
            Diagnostico.Log("Si Scratch Link u otro ScratchCable ya está abierto, ciérralo y vuelve a abrir este programa.");
            Diagnostico.Log("Pulsa una tecla para salir.");
            try { Console.ReadKey(true); } catch { }
            Diagnostico.VaciarAlSalir();
            return 1;
        }

        Iniciar(Diagnostico.LeerTeclado);
        Iniciar(delegate
        {
            if (Simular) return;
            List<string> placas = Microbits.Buscar();
            Diagnostico.Log(placas.Count == 0 ? "No veo ninguna micro:bit todavía. Conéctala por USB."
                : "micro:bit encontrada en " + string.Join(", ", placas) + ".");
        });
        Diagnostico.Log("Esperando a Scratch...");
        while (true)
        {
            TcpClient cliente = null;
            try { cliente = servidor.AcceptTcpClient(); }
            catch (SocketException e) { Diagnostico.Log("Aviso al aceptar una conexión de Scratch: " + e.SocketErrorCode + "."); }
            catch (IOException e) { Diagnostico.Log("Aviso al aceptar una conexión de Scratch: " + e.Message); }
            if (cliente == null)
            {
                Thread.Sleep(200);
                continue;
            }
            Iniciar(delegate { new Sesion(cliente).Ejecutar(); });
        }
    }
}

static class Microbits
{
    public static List<string> Buscar()
    {
        List<string> res = new List<string>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                "SELECT Name FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_0D28&PID_0204%'"))
            using (ManagementObjectCollection encontrados = s.Get())
            {
                foreach (ManagementObject o in encontrados)
                {
                    using (o)
                    {
                        Match m = Regex.Match(Convert.ToString(o["Name"]), @"\((COM\d+)\)");
                        if (m.Success && !res.Contains(m.Groups[1].Value)) res.Add(m.Groups[1].Value);
                    }
                }
            }
        }
        catch (Exception e) { Diagnostico.Log("Aviso: no pude consultar los dispositivos USB (" + e.Message + ")."); }
        res.Sort();
        return res;
    }
}

sealed class Sesion
{
    const int ServicioId = 61445;
    const string CaracRx = "5261da01-fa7e-42ab-850b-7c80220097cc";
    const int LimiteMensaje = 1048576;
    internal const int PlazoRedMs = 2000;
    const int PlazoHandshakeMs = 3000;

    static int contadorSesiones;
    static readonly byte[] Ceros = new byte[10];
    readonly int idSesion = Interlocked.Increment(ref contadorSesiones);
    readonly TcpClient cliente;
    readonly object envioLock = new object();
    readonly object jsonLock = new object();
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly ManualResetEventSlim fin = new ManualResetEventSlim();
    NetworkStream red;
    string motivo;
    int tcpCerrado;
    volatile object busqueda;
    volatile bool conectando;
    volatile ConexionPlaca placa;
    int generacion;
    int cDeScratch, maxEnvioMs, cEnviosLentos;

    public Sesion(TcpClient cliente) { this.cliente = cliente; }

    void D(string msg) { Diagnostico.Detalle("[s" + idSesion + "] " + msg); }
    void L(string msg) { Diagnostico.Log("[s" + idSesion + "] " + msg); }

    bool Abierta { get { return !fin.IsSet; } }

    bool RegistrarCierre(string causa)
    {
        if (Interlocked.CompareExchange(ref motivo, causa, null) != null) return false;
        fin.Set();
        ConexionPlaca actual = placa;
        if (actual != null) actual.Cancelar();
        return true;
    }

    public void Ejecutar()
    {
        Thread estadisticas = null;
        try
        {
            cliente.NoDelay = true;
            cliente.SendBufferSize = 8192;
            red = cliente.GetStream();
            red.WriteTimeout = PlazoRedMs;
            if (!Handshake()) return;
            red.ReadTimeout = Timeout.Infinite;
            L("Scratch se ha conectado al puente.");
            estadisticas = Program.Iniciar(BucleEstadisticas);
            while (Abierta)
            {
                string texto = LeerMensaje();
                if (texto == null) break;
                Procesar(texto);
            }
        }
        catch (EndOfStreamException) { Cerrar("fin de TCP"); }
        catch (InvalidDataException e) { Cerrar(e.Message); }
        catch (IOException e) { Cerrar("error de red: " + e.Message); }
        catch (ObjectDisposedException) { Cerrar("conexión cerrada por el puente"); }
        catch (Exception e) { Cerrar("error de sesión: " + e.GetType().Name + ": " + e.Message); }
        finally
        {
            // Cerrar TCP precede cualquier espera del puerto o de sus hilos.
            Cerrar("fin de la sesión");
            if (estadisticas != null) estadisticas.Join(250);
            ConexionPlaca actual = placa;
            if (actual != null && !actual.EsperarFin(2400)) L("El controlador de " + actual.Nombre + " sigue cerrándose.");
            L("FIN de sesión. Motivo: " + motivo);
        }
    }

    void Cerrar(string causa)
    {
        RegistrarCierre(causa);
        // No esperar el cerrojo de envío. Cerrar el socket despierta a los hilos de E/S.
        if (Interlocked.Exchange(ref tcpCerrado, 1) == 0)
            try { cliente.Close(); } catch { }
    }

    static bool EsTimeout(IOException error)
    {
        SocketException socket = error.InnerException as SocketException;
        return socket != null && (socket.SocketErrorCode == SocketError.TimedOut ||
            socket.SocketErrorCode == SocketError.WouldBlock);
    }

    bool Handshake()
    {
        Stopwatch plazo = Stopwatch.StartNew();
        StringBuilder cabecera = new StringBuilder();
        try
        {
            while (true)
            {
                int restante = PlazoHandshakeMs - (int)plazo.ElapsedMilliseconds;
                if (restante <= 0) throw new InvalidDataException("timeout de handshake");
                red.ReadTimeout = restante;
                int b = red.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                cabecera.Append((char)b);
                if (cabecera.Length > 16384) throw new InvalidDataException("cabecera HTTP demasiado larga");
                int n = cabecera.Length;
                if (n >= 4 && cabecera[n - 4] == '\r' && cabecera[n - 3] == '\n' &&
                    cabecera[n - 2] == '\r' && cabecera[n - 1] == '\n') break;
            }
        }
        catch (IOException e)
        {
            if (EsTimeout(e)) throw new InvalidDataException("timeout de handshake", e);
            throw;
        }

        string[] lineas = cabecera.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] peticion = lineas[0].Split(' ');
        if (peticion.Length != 3 || peticion[0] != "GET")
            return RechazarHttp("400 Bad Request", "petición HTTP inválida");
        if (peticion[1] != "/scratch/ble")
            return RechazarHttp("404 Not Found", "ruta WebSocket no atendida");

        string clave = null;
        foreach (string linea in lineas)
        {
            int i = linea.IndexOf(':');
            if (i <= 0) continue;
            string nombre = linea.Substring(0, i).Trim().ToLowerInvariant();
            if (nombre == "sec-websocket-key") clave = linea.Substring(i + 1).Trim();
            if (nombre == "origin" || nombre == "user-agent")
                D("conexión /scratch/ble " + linea.Substring(0, Math.Min(400, linea.Length)));
        }
        if (string.IsNullOrEmpty(clave)) return RechazarHttp("400 Bad Request", "falta Sec-WebSocket-Key");
        string acepta;
        using (SHA1 sha = SHA1.Create())
            acepta = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(clave + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        return EscribirRed(Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + acepta + "\r\n\r\n"));
    }

    bool RechazarHttp(string estado, string causa)
    {
        RegistrarCierre(causa + " (HTTP " + estado + ")");
        EscribirRed(Encoding.ASCII.GetBytes("HTTP/1.1 " + estado + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        return false;
    }

    byte[] LeerExacto(int n)
    {
        byte[] buf = new byte[n];
        int leidos = 0;
        while (leidos < n)
        {
            int r = red.Read(buf, leidos, n - leidos);
            if (r == 0) throw new EndOfStreamException();
            leidos += r;
        }
        return buf;
    }

    string LeerMensaje()
    {
        using (MemoryStream mensaje = new MemoryStream())
        {
            bool fragmentado = false;
            while (Abierta)
            {
                byte[] h = LeerExacto(2);
                bool final = (h[0] & 0x80) != 0;
                int op = h[0] & 0x0F;
                bool control = op >= 8;
                if ((h[0] & 0x70) != 0 || (h[1] & 0x80) == 0)
                    throw new InvalidDataException("cabecera WebSocket inválida");
                long len = h[1] & 0x7F;
                if (len == 126) { byte[] e = LeerExacto(2); len = (e[0] << 8) | e[1]; }
                else if (len == 127)
                {
                    byte[] e = LeerExacto(8);
                    len = 0;
                    for (int i = 0; i < e.Length; i++) len = (len << 8) | e[i];
                }
                if (len < 0 || len > LimiteMensaje || (!control && len + mensaje.Length > LimiteMensaje))
                    throw new InvalidDataException("longitud WebSocket fuera de límite");
                if (control && (!final || len > 125))
                    throw new InvalidDataException("trama WebSocket de control inválida");

                byte[] mascara = LeerExacto(4);
                byte[] datos = LeerExacto((int)len);
                for (int i = 0; i < datos.Length; i++) datos[i] ^= mascara[i % 4];

                if (op == 8)
                {
                    if (datos.Length == 1) throw new InvalidDataException("cierre WebSocket inválido");
                    string codigo = datos.Length < 2 ? "sin código" : "código " + ((datos[0] << 8) | datos[1]);
                    if (RegistrarCierre("Scratch cerró el WebSocket (" + codigo + ")") && Monitor.TryEnter(envioLock, 100))
                    {
                        try { EscribirRed(ConstruirTrama(8, datos)); }
                        finally { Monitor.Exit(envioLock); }
                    }
                    return null;
                }
                if (op == 9) { EnviarTrama(10, datos, null); continue; }
                if (op == 10) continue;
                if ((fragmentado && op != 0) || (!fragmentado && op != 1))
                    throw new InvalidDataException("secuencia de tramas WebSocket inválida");
                mensaje.Write(datos, 0, datos.Length);
                if (final) return Encoding.UTF8.GetString(mensaje.ToArray());
                fragmentado = true;
            }
            return null;
        }
    }

    static byte[] ConstruirTrama(int op, byte[] datos)
    {
        using (MemoryStream trama = new MemoryStream())
        {
            trama.WriteByte((byte)(0x80 | op));
            if (datos.Length < 126) trama.WriteByte((byte)datos.Length);
            else if (datos.Length < 65536)
            {
                trama.WriteByte(126);
                trama.WriteByte((byte)(datos.Length >> 8));
                trama.WriteByte((byte)datos.Length);
            }
            else
            {
                trama.WriteByte(127);
                for (int i = 7; i >= 0; i--) trama.WriteByte((byte)((long)datos.Length >> (8 * i)));
            }
            trama.Write(datos, 0, datos.Length);
            return trama.ToArray();
        }
    }

    bool EscribirRed(byte[] trama)
    {
        try { red.Write(trama, 0, trama.Length); return true; }
        catch (IOException e) { Cerrar(EsTimeout(e) ? "timeout de envío a Scratch" : "fallo de envío a Scratch: " + e.Message); }
        catch (ObjectDisposedException) { Cerrar("conexión cerrada durante el envío"); }
        return false;
    }

    bool EnviarTrama(int op, byte[] datos, Func<bool> vigente)
    {
        Stopwatch reloj = Stopwatch.StartNew();
        if (!Monitor.TryEnter(envioLock, PlazoRedMs))
        {
            Cerrar("timeout de envío a Scratch (otro envío sigue bloqueado)");
            return false;
        }
        try
        {
            if (!Abierta || (vigente != null && !vigente())) return false;
            if (!EscribirRed(ConstruirTrama(op, datos))) return false;
        }
        finally { Monitor.Exit(envioLock); }
        int ms = (int)reloj.ElapsedMilliseconds;
        Metricas.Maximo(ref maxEnvioMs, ms);
        if (ms > 100) Interlocked.Increment(ref cEnviosLentos);
        return true;
    }

    bool Enviar(Dictionary<string, object> msg, Func<bool> vigente = null)
    {
        string texto;
        lock (jsonLock) texto = json.Serialize(msg);
        return EnviarTrama(1, Encoding.UTF8.GetBytes(texto), vigente);
    }

    void Responder(object id, object resultado)
    {
        if (id == null) return;
        Enviar(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", resultado } });
    }

    bool Notificar(string metodo, Dictionary<string, object> parametros, Func<bool> vigente)
    {
        return Enviar(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "method", metodo }, { "params", parametros } }, vigente);
    }

    void Procesar(string texto)
    {
        Dictionary<string, object> msg;
        try { lock (jsonLock) msg = json.Deserialize<Dictionary<string, object>>(texto); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (msg == null || !msg.ContainsKey("method")) return;
        string metodo = msg["method"] as string;
        object id = msg.ContainsKey("id") ? msg["id"] : null;
        Dictionary<string, object> p = (msg.ContainsKey("params") ? msg["params"] : null) as Dictionary<string, object>
            ?? new Dictionary<string, object>();
        ConexionPlaca actual = placa;
        Interlocked.Increment(ref cDeScratch);

        switch (metodo)
        {
            case "discover":
                D("de Scratch: discover");
                Responder(id, null);
                if (busqueda == null && (actual == null || actual.Cancelada) && Abierta)
                {
                    object turno = new object();
                    busqueda = turno;
                    Program.Iniciar(delegate { BucleBusqueda(turno); });
                }
                break;
            case "connect":
                Conectar(id, p.ContainsKey("peripheralId") ? p["peripheralId"] as string : null);
                break;
            case "read":
                D("de Scratch: read");
                Responder(id, new Dictionary<string, object>
                {
                    { "message", Convert.ToBase64String(actual == null ? Ceros : actual.Ultimo) },
                    { "encoding", "base64" }
                });
                object iniciar;
                if (actual != null && p.TryGetValue("startNotifications", out iniciar) && object.Equals(iniciar, true))
                    actual.Suscrita = true;
                break;
            case "startNotifications":
                D("de Scratch: startNotifications");
                Responder(id, null);
                if (actual != null) actual.Suscrita = true;
                break;
            case "stopNotifications":
                D("de Scratch: stopNotifications");
                if (actual != null) actual.Suscrita = false;
                Responder(id, null);
                break;
            case "write":
                byte[] datos;
                try { datos = Convert.FromBase64String(p.ContainsKey("message") ? p["message"] as string : null); }
                catch (ArgumentException) { datos = null; }
                catch (FormatException) { datos = null; }
                Orden orden = new Orden(id, datos);
                if (datos == null || datos.Length == 0 || datos.Length > 64) D(orden.Resultado("mensaje inválido"));
                else if (actual == null || actual.Cancelada) D(orden.Resultado("sin conexión de placa"));
                else actual.Encolar(orden);
                Responder(id, datos == null ? 0 : datos.Length);
                break;
            case "getServices":
                D("de Scratch: getServices");
                Responder(id, new object[] { ServicioId });
                break;
            default:
                Responder(id, null);
                break;
        }
    }

    void BucleBusqueda(object turno)
    {
        HashSet<string> anunciadas = new HashSet<string>();
        bool avisado = false;
        while (Abierta && busqueda == turno)
        {
            List<string> puertos = Program.Simular ? new List<string> { Program.PlacaSimulada } : Microbits.Buscar();
            foreach (string puerto in puertos)
            {
                if (!Abierta || busqueda != turno || conectando) break;
                if (anunciadas.Contains(puerto)) continue;
                string nombre = Program.Simular ? "micro:bit simulada" : "micro:bit por cable (" + puerto + ")";
                if (Notificar("didDiscoverPeripheral", new Dictionary<string, object>
                {
                    { "peripheralId", puerto }, { "name", nombre }, { "rssi", -30 }
                }, delegate { return busqueda == turno && !conectando; }))
                {
                    anunciadas.Add(puerto);
                    L("Ofrezco a Scratch " + nombre + ".");
                }
            }
            anunciadas.IntersectWith(puertos);
            if (puertos.Count == 0 && !avisado && Abierta && busqueda == turno && !conectando)
            {
                L("Scratch busca micro:bit, pero no hay ninguna conectada por USB.");
                avisado = true;
            }
            if (fin.Wait(1000)) break;
        }
    }

    void Conectar(object id, string puerto)
    {
        conectando = true;
        try
        {
            string error = AbrirPlaca(puerto);
            if (error == null)
            {
                busqueda = null;
                Responder(id, null);
            }
            else if (id != null)
            {
                L(error);
                Enviar(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id },
                    { "error", new Dictionary<string, object> { { "code", -32603 }, { "message", error } } } });
            }
        }
        finally { conectando = false; }
    }

    string AbrirPlaca(string puerto)
    {
        bool valido = Program.Simular ? puerto == Program.PlacaSimulada : Regex.IsMatch(puerto ?? "", @"\ACOM[0-9]{1,5}\z");
        D("de Scratch: connect " + (valido ? puerto : "(identificador inválido)"));
        if (!valido) return "Identificador de micro:bit inválido.";
        ConexionPlaca anterior = placa;
        if (anterior != null)
        {
            anterior.Cancelar();
            if (!anterior.EsperarFin(2400)) return "La conexión anterior a " + anterior.Nombre + " todavía se está cerrando.";
            placa = null;
        }
        if (!Abierta) return "Scratch ya se desconectó.";
        int turno = ++generacion;
        ConexionPlaca nueva = new ConexionPlaca(puerto,
            delegate (string mensaje) { D("[g" + turno + "] " + mensaje); },
            delegate (string mensaje) { L("[g" + turno + "] " + mensaje); },
            EnviarMuestra, Cerrar);
        placa = nueva;
        if (!Abierta) nueva.Cancelar();
        string error = nueva.Abrir();
        if (error != null)
        {
            nueva.Cancelar();
            placa = null;
            if (!nueva.EsperarFin(500)) D("[g" + turno + "] El controlador de " + puerto + " sigue cerrándose.");
            return error;
        }
        L("[g" + turno + "] Conectada la micro:bit (" + nueva.Nombre + ").");
        Program.Iniciar(delegate { Diagnostico.GuardarFicha("conectada " + nueva.Nombre); });
        return null;
    }

    bool EnviarMuestra(ConexionPlaca origen, byte[] muestra)
    {
        return Notificar("characteristicDidChange", new Dictionary<string, object>
        {
            { "serviceId", ServicioId }, { "characteristicId", CaracRx },
            { "message", Convert.ToBase64String(muestra) }, { "encoding", "base64" }
        }, delegate { return placa == origen && !origen.Cancelada && origen.Suscrita; });
    }

    void BucleEstadisticas()
    {
        while (!fin.Wait(2000))
        {
            ConexionPlaca actual = placa;
            D("cada 2 s: de Scratch " + Interlocked.Exchange(ref cDeScratch, 0) +
                ", envío más lento " + Interlocked.Exchange(ref maxEnvioMs, 0) + " ms (" +
                Interlocked.Exchange(ref cEnviosLentos, 0) + " lentos), " +
                (actual == null || actual.Cancelada ? "sin placa" : actual.Resumen()));
        }
    }
}

static class Metricas
{
    public static void Maximo(ref int maximo, int valor)
    {
        int anterior;
        do
        {
            anterior = Interlocked.CompareExchange(ref maximo, 0, 0);
            if (valor <= anterior) return;
        } while (Interlocked.CompareExchange(ref maximo, valor, anterior) != anterior);
    }
}
