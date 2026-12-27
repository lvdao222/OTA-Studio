using System;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace OtaStudio.Services
{
    public class NdmDatabase
    {
        public string Path { get; }
        public bool Available => File.Exists(Path);

        public NdmDatabase(string path) { Path = path ?? ""; }

        private SqliteConnection Open()
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadOnly };
            var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            return connection;
        }

        public long MaxId()
        {
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COALESCE(MAX(id), 0) FROM downloads";
                return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        public NdmRecord FindNew(long afterId, string expectedUrl = "", string filename = "")
        {
            try
            {
                using (var connection = Open())
                using (var command = connection.CreateCommand())
                {
                    if (!string.IsNullOrEmpty(expectedUrl))
                    {
                        command.CommandText = "SELECT * FROM downloads WHERE id > $id AND url = $value ORDER BY id DESC LIMIT 1";
                        command.Parameters.AddWithValue("$value", expectedUrl);
                    }
                    else if (!string.IsNullOrEmpty(filename))
                    {
                        command.CommandText = "SELECT * FROM downloads WHERE id > $id AND filename = $value ORDER BY id DESC LIMIT 1";
                        command.Parameters.AddWithValue("$value", filename);
                    }
                    else return null;
                    command.Parameters.AddWithValue("$id", afterId);
                    using (var reader = command.ExecuteReader())
                        return reader.Read() ? ReadRecord(reader) : null;
                }
            }
            catch { return null; }
        }

        public NdmRecord FindById(long? taskId)
        {
            if (!taskId.HasValue) return null;
            try
            {
                using (var connection = Open())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT * FROM downloads WHERE id = $id";
                    command.Parameters.AddWithValue("$id", taskId.Value);
                    using (var reader = command.ExecuteReader())
                        return reader.Read() ? ReadRecord(reader) : null;
                }
            }
            catch { return null; }
        }

        private static NdmRecord ReadRecord(SqliteDataReader reader)
        {
            return new NdmRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                Url = GetString(reader, "url"),
                Filename = GetString(reader, "filename"),
                Status = GetString(reader, "status"),
                ExpectedSize = GetLong(reader, "filesize"),
                Folder = GetString(reader, "folderpath"),
                Error = GetString(reader, "errortext")
            };
        }

        private static string GetString(SqliteDataReader reader, string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);
        }

        private static long GetLong(SqliteDataReader reader, string name)
        {
            var ordinal = reader.GetOrdinal(name);
            if (reader.IsDBNull(ordinal)) return 0;
            long value;
            return long.TryParse(Convert.ToString(reader.GetValue(ordinal)), out value) ? value : 0;
        }
    }

    public class NdmBridge
    {
        public int Port { get; }
        public NdmDatabase Database { get; }

        public NdmBridge(int port, string databasePath)
        {
            Port = port;
            Database = new NdmDatabase(databasePath);
        }

        public void Submit(string url, string filename, string title, long size, string contentType)
        {
            var safeName = (filename ?? "").Replace("\"", "").Replace("\r", "").Replace("\n", "");
            var safeTitle = (title ?? "").Replace("\r", " ").Replace("\n", " ");
            var lines = new[]
            {
                "1:GET", "2:" + url, "6:normal", "4:" + safeTitle, "5:https://www.oppo.com/",
                "Content-Disposition: attachment; filename=\"" + safeName + "\"",
                "Content-Type: " + (string.IsNullOrEmpty(contentType) ? "application/zip" : contentType),
                "8:application/zip", size > 0 ? "7:" + size : null
            };
            var message = string.Join("\r\n", lines.Where(item => item != null)) + "\r\n";
            if (Encoding.UTF8.GetByteCount(message) > 118784) throw new ServiceException("提交给 NDM 的消息过长");
            try
            {
                using (var socket = new ClientWebSocket())
                {
                    socket.Options.AddSubProtocol("neatextension.v1");
                    socket.Options.SetRequestHeader("Origin", "chrome-extension://ota-studio");
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                    {
                        socket.ConnectAsync(new Uri("ws://127.0.0.1:" + Port + "/download"), timeout.Token).GetAwaiter().GetResult();
                        var bytes = Encoding.UTF8.GetBytes(message);
                        socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeout.Token).GetAwaiter().GetResult();
                        Thread.Sleep(150);
                        try { socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "submitted", CancellationToken.None).Wait(1000); } catch { }
                    }
                }
            }
            catch (Exception error)
            {
                throw new ServiceException("无法把任务提交给 NDM：" + error.Message, error);
            }
        }

        public NdmRecord WaitForTask(long afterId, string url, int timeoutSeconds = 18)
        {
            var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < end)
            {
                var record = Database.FindNew(afterId, expectedUrl: url);
                if (record != null) return record;
                Thread.Sleep(500);
            }
            return null;
        }
    }
}
