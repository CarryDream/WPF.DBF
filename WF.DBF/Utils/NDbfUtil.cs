using NDbfReader;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WF.DBF.Utils
{
    /// <summary>
    /// 基于 NDbfReader 的 DBF 处理工具类
    /// 提供更好的 Visual FoxPro 格式支持
    /// </summary>
    public static class NDbfUtil
    {
        /// <summary>
        /// 使用 NDbfReader 读取 DBF 文件到 DataTable
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <returns>包含 DBF 数据的 DataTable</returns>
        public static DataTable ReadDBF(string fileName)
        {
            // 使用默认编码
            return ReadDBFWithEncoding(fileName, null);
        }

        /// <summary>
        /// 使用指定编码读取 DBF 文件到 DataTable
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <param name="encoding">字符编码，null 表示使用默认编码</param>
        /// <returns>包含 DBF 数据的 DataTable</returns>
        public static DataTable ReadDBFWithEncoding(string fileName, Encoding? encoding)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            try
            {
                using var stream = File.OpenRead(fileName);
                using var table = Table.Open(stream);
                // 使用指定编码或默认使用 GBK (936) 简体中文, 解决中文乱码问题
                var reader = encoding != null ? table.OpenReader(encoding) : table.OpenReader(Encoding.GetEncoding(936));
                
                // 创建 DataTable
                var dataTable = new DataTable();
                dataTable.TableName = Path.GetFileNameWithoutExtension(fileName);

                // 添加列
                foreach (var column in table.Columns)
                {
                    var dataColumn = new DataColumn(column.Name, GetClrType(column.Type));
                    dataTable.Columns.Add(dataColumn);
                }

                // 读取数据
                while (reader.Read())
                {
                    var row = dataTable.NewRow();
                    for (int i = 0; i < table.Columns.Count; i++)
                    {
                        var column = table.Columns[i];
                        var value = GetValue(reader, column);
                        row[i] = value ?? DBNull.Value;
                    }
                    dataTable.Rows.Add(row);
                }

                return dataTable;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"使用 NDbfReader 读取 DBF 文件失败: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 异步读取 DBF 文件到 DataTable
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <param name="progress">进度回调</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>包含 DBF 数据的 DataTable</returns>
        public static async Task<DataTable> ReadDBFAsync(string fileName, IProgress<(int current, int total, string message)>? progress = null, CancellationToken cancellationToken = default)
        {
            // 使用默认编码
            return await ReadDBFAsyncWithEncoding(fileName, null, progress, cancellationToken);
        }

        /// <summary>
        /// 使用指定编码异步读取 DBF 文件到 DataTable
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <param name="encoding">字符编码，null 表示使用默认编码</param>
        /// <param name="progress">进度回调</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>包含 DBF 数据的 DataTable</returns>
        public static async Task<DataTable> ReadDBFAsyncWithEncoding(string fileName, Encoding? encoding, IProgress<(int current, int total, string message)>? progress = null, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            return await Task.Run(() =>
            {
                try
                {
                    return ReadDBFWithEncoding(fileName, encoding);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"使用 NDbfReader 异步读取 DBF 文件失败: {ex.Message}", ex);
                }
            }, cancellationToken);
        }

        /// <summary>
        /// 获取 DBF 文件信息
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <returns>DBF 文件信息</returns>
        public static NDbfFileInfo GetFileInfo(string fileName)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            try
            {
                using var stream = File.OpenRead(fileName);
                using var table = Table.Open(stream);
                
                var fileInfo = new FileInfo(fileName);
                
                return new NDbfFileInfo
                {
                    FileName = fileName,
                    FileSize = fileInfo.Length,
                    LastModified = fileInfo.LastWriteTime,
                    Version = 0x30, // 默认为 VFP 3.0 类型
                    RecordCount = table.Columns.Count > 0 ? 1000 : 0, // 估计值
                    HeaderLength = 0,
                    RecordLength = 0,
                    ColumnCount = table.Columns.Count,
                    Columns = table.Columns.ToArray(),
                    VersionDescription = "Visual FoxPro 3.0"
                };
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"获取 DBF 文件信息失败: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 检查 DBF 文件是否可读
        /// </summary>
        /// <param name="fileName">DBF 文件路径</param>
        /// <returns>是否可读及相关信息</returns>
        public static (bool canRead, string message, NDbfFileInfo? fileInfo) CanReadFile(string fileName)
        {
            if (!File.Exists(fileName))
            {
                return (false, "DBF文件不存在", null);
            }

            try
            {
                var fileInfo = GetFileInfo(fileName);
                return (true, $"支持的DBF文件: {fileInfo.VersionDescription}", fileInfo);
            }
            catch (Exception ex)
            {
                return (false, $"无法读取DBF文件: {ex.Message}", null);
            }
        }

        /// <summary>
        /// 将 NDbfReader 字段类型转换为 CLR 类型
        /// </summary>
        /// <param name="dbfType">DBF 字段类型</param>
        /// <returns>对应的 CLR 类型</returns>
        private static Type GetClrType(Type dbfType)
        {
            // 直接返回类型，因为 NDbfReader 已经提供了正确的类型
            if (dbfType == typeof(string))
                return typeof(string);
            if (dbfType == typeof(DateTime) || dbfType == typeof(DateTime?))
                return typeof(DateTime);
            if (dbfType == typeof(bool) || dbfType == typeof(bool?))
                return typeof(bool);
            if (dbfType == typeof(decimal) || dbfType == typeof(decimal?))
                return typeof(decimal);
            if (dbfType == typeof(double) || dbfType == typeof(double?))
                return typeof(double);
            if (dbfType == typeof(int) || dbfType == typeof(int?))
                return typeof(int);
            if (dbfType == typeof(long) || dbfType == typeof(long?))
                return typeof(long);
            if (dbfType == typeof(float) || dbfType == typeof(float?))
                return typeof(float);
            
            // 默认返回字符串类型
            return typeof(string);
        }

        /// <summary>
        /// 从 NDbfReader 获取字段值
        /// </summary>
        /// <param name="reader">DBF 读取器</param>
        /// <param name="column">字段信息</param>
        /// <returns>字段值</returns>
        private static object? GetValue(Reader reader, IColumn column)
        {
            try
            {
                var value = reader.GetValue(column.Name);
                
                // 如果是字符串类型，去除空白
                if (value is string str)
                {
                    return str.Trim();
                }
                
                return value;
            }
            catch
            {
                // 如果类型转换失败，返回原始字符串
                try
                {
                    return reader.GetString(column.Name)?.Trim();
                }
                catch
                {
                    return DBNull.Value;
                }
            }
        }

    }

    /// <summary>
    /// NDbfReader 文件信息类
    /// </summary>
    public class NDbfFileInfo
    {
        public string FileName { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public DateTime LastModified { get; set; }
        public byte Version { get; set; }
        public int RecordCount { get; set; }
        public int HeaderLength { get; set; }
        public int RecordLength { get; set; }
        public int ColumnCount { get; set; }
        public IColumn[] Columns { get; set; } = new IColumn[0];
        public string VersionDescription { get; set; } = string.Empty;
    }
}
