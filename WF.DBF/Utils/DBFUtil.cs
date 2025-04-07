using SocialExplorer.IO.FastDBF;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.OleDb;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WF.DBF.Utils
{
    #region TDbfTable更新历史
    //-----------------------------------------------------------------------------------------------
    // 1) 2013-06-10: (1) 自 ReadDbf.cs 移植过来
    //                (2) 读记录时, 首先读删除标志字节, 然后读记录. 原代码这个地方忽略了删除标志字节.
    //                (3) 原代码 MoveNext() 后没有再判是否文件尾, 在读修改结构后的表时报错误.
    // 2) 2013-06-11: (1) int.money.decimal.double 直接用 BitConverter 转换函数
    //                (2) Date类型转换时, 如果字符串为空, 则为1899-12-30日.
    //                (3) Time类型转换时, 如果天数和毫秒数全为0, 则为1899-12-30日.
    //                (4) Time类型转换时, 毫秒数存在误差, 有1000以下的整数数, 需要+1秒.
    //                (5) 读记录值时,  在定位首指针后, 顺序读每个记录数组.
    // 3) 2013-06-17  (1) 打开文件后需要关闭文件流, 增加一个 CloseFileStream() 方法
    // 4) 2013-06-18  (1) 把 CloseFileStream() 放到 try{}finally{} 结构中
    //-----------------------------------------------------------------------------------------------------
    #endregion

    internal class DBFUtil
    {

        #region 获取文件编码
        /// <summary>
        /// 获取DBF文件的字符编码（增强版）
        /// </summary>
        /// <param name="dbfFilePath">DBF文件路径</param>
        /// <returns>检测到的编码</returns>
        public static System.Text.Encoding GetDBFFileEncoding(string dbfFilePath)
        {
            // 修复：确保文件流被正确关闭
            using (System.IO.FileStream fs = new System.IO.FileStream(dbfFilePath, System.IO.FileMode.Open, System.IO.FileAccess.Read))
            {
                return GetDBFFileEncoding(fs);
            }
        }

        /// <summary>
        /// 从文件流获取DBF文件的字符编码（增强版）
        /// </summary>
        /// <param name="fs">文件流</param>
        /// <returns>检测到的编码</returns>
        public static System.Text.Encoding GetDBFFileEncoding(System.IO.FileStream fs)
        {
            string encoding = "GBK"; // 默认编码改为GBK，兼容性更好
            byte[] buffer = new byte[1];
            
            // 保存当前位置，读取完成后恢复
            long originalPosition = fs.Position;
            
            try
            {
                // 首先检查文件头的版本信息
                fs.Seek(0, System.IO.SeekOrigin.Begin);
                byte[] versionBuffer = new byte[1];
                fs.Read(versionBuffer, 0, 1);
                byte version = versionBuffer[0];
                
                // 根据DBF版本预判编码
                string predictedEncoding = PredictEncodingByVersion(version);
                
                // 读取位置29的编码标识字节
                fs.Seek(29, System.IO.SeekOrigin.Begin);
                int bytesRead = fs.Read(buffer, 0, 1);
                
                // 检查是否成功读取
                if (bytesRead == 0)
                {
                    System.Diagnostics.Debug.WriteLine($"警告：无法读取编码信息，使用预判编码{predictedEncoding}");
                    return GetEncoding(predictedEncoding);
                }
                
                // 根据编码标识字节确定编码
                encoding = GetEncodingFromCodePageByte(buffer[0]);
                
                // 如果编码标识字节为0或未知，使用预判编码
                if (buffer[0] == 0x00 || encoding == "GB2312")
                {
                    System.Diagnostics.Debug.WriteLine($"使用预判编码：{predictedEncoding}，编码字节：0x{buffer[0]:X2}");
                    encoding = predictedEncoding;
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"检测到编码：{encoding}，编码字节：0x{buffer[0]:X2}");
                }
                
                // 增强的编码检测：如果检测到的编码不是中文编码，尝试用智能检测
                if (!IsChineseEncoding(encoding))
                {
                    encoding = SmartDetectChineseEncoding(fs, predictedEncoding);
                }
                
                return GetEncoding(encoding);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"读取文件编码时出错: {ex.Message}，使用默认编码GBK");
                return GetEncoding("GBK");
            }
            finally
            {
                // 恢复文件流位置
                try
                {
                    fs.Position = originalPosition;
                }
                catch
                {
                    // 如果无法恢复位置，忽略错误
                }
            }
        }
        
        /// <summary>
        /// 根据DBF版本预判编码
        /// </summary>
        /// <param name="version">DBF版本字节</param>
        /// <returns>预判的编码</returns>
        private static string PredictEncodingByVersion(byte version)
        {
            return version switch
            {
                // Visual FoxPro 文件通常使用GBK
                0x30 or 0x31 or 0x32 => "GBK",
                // FoxPro 文件
                0xF5 or 0xFB => "GBK",
                // dBASE 文件，优先使用GBK以获得更好的中文支持
                0x02 or 0x03 or 0x04 or 0x05 or 0x83 or 0x8B => "GBK",
                // 其他情况
                _ => "GBK"
            };
        }
        
        /// <summary>
        /// 检查编码是否为中文编码
        /// </summary>
        /// <param name="encodingName">编码名称</param>
        /// <returns>是否为中文编码</returns>
        private static bool IsChineseEncoding(string encodingName)
        {
            string upperName = encodingName.ToUpper();
            return upperName == "GB2312" || upperName == "GBK" || upperName == "GB18030" || upperName == "BIG5";
        }
        
        /// <summary>
        /// 智能检测中文编码
        /// </summary>
        /// <param name="fs">文件流</param>
        /// <param name="fallbackEncoding">回退编码</param>
        /// <returns>检测到的编码</returns>
        private static string SmartDetectChineseEncoding(System.IO.FileStream fs, string fallbackEncoding)
        {
            try
            {
                // 保存当前位置
                long originalPosition = fs.Position;
                
                // 读取部分数据样本进行编码检测
                fs.Seek(32, System.IO.SeekOrigin.Begin); // 跳过文件头
                byte[] sample = new byte[Math.Min(1024, fs.Length - 32)];
                fs.Read(sample, 0, sample.Length);
                
                // 恢复位置
                fs.Position = originalPosition;
                
                // 尝试不同的中文编码
                string[] encodings = { "GBK", "GB2312", "GB18030", "BIG5" };
                
                foreach (string encoding in encodings)
                {
                    try
                    {
                        var enc = GetEncoding(encoding);
                        string decoded = enc.GetString(sample);
                        
                        // 检查解码结果是否包含合理的中文字符
                        if (ContainsValidChineseCharacters(decoded))
                        {
                            System.Diagnostics.Debug.WriteLine($"智能检测到中文编码：{encoding}");
                            return encoding;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }
                
                return fallbackEncoding;
            }
            catch
            {
                return fallbackEncoding;
            }
        }

        /// <summary>
        /// 使用FastDBF读取DBF文件
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>DataTable对象</returns>
        private static DataTable ReadWithFastDBF(string fileName)
        {
            // 获取文件编码
            Encoding encoding = GetDBFFileEncoding(fileName);
            
            // 返回的结果集
            DataTable dt = new DataTable();
            dt.TableName = Path.GetFileNameWithoutExtension(fileName);
            
            // 获取 dbf 文件对象
            DbfFile dbf = new DbfFile(encoding);
            dbf.Open(fileName, FileMode.Open);

            // 创建 DataTable 的列
            DbfHeader dh = dbf.Header;
            for (int index = 0; index < dh.ColumnCount; index++)
            {
                dt.Columns.Add(dh[index].Name);
            }

            return ReadDbfRecords(dbf, dt);
        }

        /// <summary>
        /// 检查字符串是否包含中文字符
        /// </summary>
        /// <param name="input">输入字符串</param>
        /// <returns>是否包含中文字符</returns>
        private static bool ContainsValidChineseCharacters(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            
            int chineseCount = 0;
            int totalCount = 0;
            
            foreach (char c in text)
            {
                totalCount++;
                if ((c >= 0x4e00 && c <= 0x9fff) || // 基本中文字符
                    (c >= 0x3400 && c <= 0x4dbf) || // 中文扩展A区
                    (c >= 0xf900 && c <= 0xfaff))   // 中文兼容表意文字
                {
                    chineseCount++;
                }
            }
            
            // 如果中文字符占比超过5%，认为是有效的中文文本
            return totalCount > 0 && (double)chineseCount / totalCount > 0.05;
        }
        
        /// <summary>
        /// 根据编码标识字节获取编码名称
        /// </summary>
        /// <param name="codePage">编码字节</param>
        /// <returns>编码名称</returns>
        private static string GetEncodingFromCodePageByte(byte codePage)
        {
            return codePage switch
            {
                0x01 => "ASCII",
                0x02 => "ASCII", // 850 - Multilingual
                0x03 => "ASCII", // 1252 - Windows ANSI
                0x08 => "GB2312", // 865 - Nordic
                0x09 => "ASCII", // 437 - U.S. MS-DOS
                0x0A => "ASCII", // 850 - Multilingual MS-DOS
                0x0B => "ASCII", // 437 - U.S. MS-DOS
                0x0D => "ASCII", // 437 - U.S. MS-DOS
                0x0E => "ASCII", // 850 - Multilingual MS-DOS
                0x0F => "ASCII", // 437 - U.S. MS-DOS
                0x10 => "ASCII", // 850 - Multilingual MS-DOS
                0x11 => "ASCII", // 437 - U.S. MS-DOS
                0x12 => "ASCII", // 850 - Multilingual MS-DOS
                0x13 => "ASCII", // 932 - Japanese Shift-JIS
                0x14 => "ASCII", // 850 - Multilingual MS-DOS
                0x15 => "ASCII", // 437 - U.S. MS-DOS
                0x16 => "ASCII", // 850 - Multilingual MS-DOS
                0x17 => "ASCII", // 865 - Nordic MS-DOS
                0x18 => "ASCII", // 437 - U.S. MS-DOS
                0x19 => "ASCII", // 437 - U.S. MS-DOS
                0x1A => "ASCII", // 850 - Multilingual MS-DOS
                0x1B => "ASCII", // 437 - U.S. MS-DOS
                0x1C => "ASCII", // 863 - French Canadian MS-DOS
                0x1D => "ASCII", // 850 - Multilingual MS-DOS
                0x1F => "ASCII", // 852 - Eastern European MS-DOS
                0x22 => "ASCII", // 852 - Eastern European MS-DOS
                0x23 => "ASCII", // 852 - Eastern European MS-DOS
                0x24 => "ASCII", // 860 - Portuguese MS-DOS
                0x25 => "ASCII", // 850 - Multilingual MS-DOS
                0x26 => "ASCII", // 866 - Russian MS-DOS
                0x37 => "ASCII", // 850 - Multilingual MS-DOS
                0x40 => "ASCII", // 852 - Eastern European MS-DOS
                0x4D => "GBK", // 936 - Chinese GBK
                0x4E => "BIG5", // 950 - Chinese Big5
                0x4F => "ASCII", // 874 - Thai
                0x50 => "ASCII", // 1252 - Windows ANSI
                0x51 => "ASCII", // 1252 - Windows ANSI
                0x52 => "ASCII", // 1252 - Windows ANSI
                0x53 => "ASCII", // 1252 - Windows ANSI
                0x54 => "ASCII", // 1252 - Windows ANSI
                0x55 => "ASCII", // 1252 - Windows ANSI
                0x56 => "ASCII", // 1252 - Windows ANSI
                0x57 => "ASCII", // 1252 - Windows ANSI
                0x58 => "ASCII", // 1252 - Windows ANSI
                0x59 => "ASCII", // 1252 - Windows ANSI
                0x64 => "ASCII", // 852 - Eastern European MS-DOS
                0x65 => "ASCII", // 866 - Russian MS-DOS
                0x66 => "ASCII", // 865 - Nordic MS-DOS
                0x67 => "ASCII", // 861 - Icelandic MS-DOS
                0x68 => "ASCII", // 895 - Kamenicky (Czech) MS-DOS
                0x69 => "ASCII", // 620 - Mazovia (Polish) MS-DOS
                0x6A => "ASCII", // 737 - Greek MS-DOS
                0x6B => "ASCII", // 857 - Turkish MS-DOS
                0x6C => "ASCII", // 863 - French Canadian MS-DOS
                0x78 => "GBK", // 950 - Chinese Big5
                0x79 => "ASCII", // 949 - Korean
                0x7A => "ASCII", // 936 - Chinese GBK
                0x7B => "ASCII", // 932 - Japanese Shift-JIS
                0x7C => "ASCII", // 874 - Thai
                0x86 => "GBK", // 936 - Chinese GBK
                0x87 => "ASCII", // 1252 - Windows ANSI
                0x88 => "ASCII", // 1252 - Windows ANSI
                0xC8 => "ASCII", // 1250 - Eastern European Windows
                0xC9 => "ASCII", // 1251 - Russian Windows
                0xCA => "ASCII", // 1254 - Turkish Windows
                0xCB => "ASCII", // 1253 - Greek Windows
                0xCC => "ASCII", // 1257 - Baltic Windows
                // 传统编码检测保持不变
                0x43 => "ASCII",
                0x45 => "GBK",
                0x46 => "GB2312",
                // 0x55 => "UTF-8",
                _ => "GB2312" // 默认编码
            };
        }

        public static System.Text.Encoding GetEncoding(string encodingName)
        {
            if (string.IsNullOrEmpty(encodingName) == true)
            {
                return System.Text.Encoding.Default;
            }

            string upperEncodingName = encodingName.ToUpper();
            
            // 注册字符集支持（一次注册，所有中文编码都可用）
            System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            
            return upperEncodingName switch
            {
                "GB2312" => System.Text.Encoding.GetEncoding("GB2312"),
                "GBK" => System.Text.Encoding.GetEncoding("GBK"),
                "GB18030" => System.Text.Encoding.GetEncoding("GB18030"),
                "BIG5" => System.Text.Encoding.GetEncoding("BIG5"),
                "UNICODE" => System.Text.Encoding.Unicode,
                "UTF8" or "UTF-8" => System.Text.Encoding.UTF8,
                "UTF7" or "UTF-7" => System.Text.Encoding.UTF7,
                "UTF32" or "UTF-32" => System.Text.Encoding.UTF32,
                "ASCII" => System.Text.Encoding.ASCII,
                _ => System.Text.Encoding.Default
            };
        }
        #endregion

        /// <summary>
        /// 检查字符串是否包含中文字符
        /// </summary>
        /// <param name="input">输入字符串</param>
        /// <returns>是否包含中文字符</returns>
        private static bool ContainsChinese(string input)
        {
            if (string.IsNullOrEmpty(input)) return false;
            
            // 使用Unicode范围检查中文字符
            // 包括：基本中文字符 (\u4e00-\u9fff)、中文扩展A区 (\u3400-\u4dbf)、中文扩展B区 (\u20000-\u2a6df)
            foreach (char c in input)
            {
                if ((c >= 0x4e00 && c <= 0x9fff) || // 基本中文字符
                    (c >= 0x3400 && c <= 0x4dbf) || // 中文扩展A区
                    (c >= 0xf900 && c <= 0xfaff) || // 中文兼容表意文字
                    (c >= 0x3000 && c <= 0x303f))   // 中文标点符号
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 从DBF读取文件到DataTable
        /// </summary>
        /// <param name="fileName"></param>
        /// <returns></returns>
        public static DataTable DBFToDataTable(string fileName) {
            // 首先尝试使用 NDbfReader（对 Visual FoxPro 支持更好），但传入正确的编码
            try
            {
                return NDbfUtil.ReadDBFWithEncoding(fileName, GetDBFFileEncoding(fileName));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"NDbfReader 读取失败，尝试使用 FastDBF: {ex.Message}");
                // 如果 NDbfReader 失败，继续使用原有的 FastDBF 逻辑
                try
                {
                    return ReadWithFastDBF(fileName);
                }
                catch (Exception fastDbfEx)
                {
                    System.Diagnostics.Debug.WriteLine($"FastDBF 也读取失败: {fastDbfEx.Message}");
                    // 如果都失败，继续原有的详细检查逻辑
                }
            }
            // 检查文件是否存在
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            // 获取详细的DBF文件信息
            DBFFileInfo fileInfo;
            try
            {
                fileInfo = GetDBFFileInfo(fileName);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"无法读取DBF文件信息: {ex.Message}", ex);
            }

            // 特殊处理Visual FoxPro文件
            if (fileInfo.Version == 0x30 || fileInfo.Version == 0x31 || fileInfo.Version == 0x32)
            {
                try
                {
                    return ReadVisualFoxProDBF(fileName);
                }
                catch (Exception ex)
                {
                    // 如果专门的VFP读取方法也失败，继续尝试标准方法
                    System.Diagnostics.Debug.WriteLine($"VFP专用读取方法失败: {ex.Message}");
                    // 对于 VFP 3.0，如果所有方法都失败，提供更详细的错误信息
                    if (fileInfo.Version == 0x30)
                    {
                        throw new NotSupportedException($"Visual FoxPro 3.0 (Type 48) 文件读取失败。\n\n" +
                            $"原因: {ex.Message}\n\n" +
                            GetVFPConversionGuide());
                    }
                }
            }

            // 先尝试直接读取，如果失败再进行详细的类型检查
            try
            {
                // 获取文件编码
                Encoding encoding = GetDBFFileEncoding(fileName);
                // 返回的结果集
                DataTable dt = new DataTable();
                // 获取 dbf 文件对象
                DbfFile dbf = new DbfFile(encoding);
                dbf.Open(fileName, FileMode.Open);

                // 创建 DataTable 的列
                DbfHeader dh = dbf.Header;
                for (int index = 0; index < dh.ColumnCount; index++)
                {
                    dt.Columns.Add(dh[index].Name);
                }

                return ReadDbfRecords(dbf, dt);
            }
            catch (Exception ex)
            {
                // 如果直接读取失败，检查是否为不支持的类型
                if (ex.Message.Contains("Unsupported DBF reader Type"))
                {
                    // 提取类型编号
                    var match = System.Text.RegularExpressions.Regex.Match(ex.Message, @"Type (\d+)");
                    string typeNumber = match.Success ? match.Groups[1].Value : "未知";
                    
                    string errorMessage = $"不支持的DBF文件类型 (Type {typeNumber}): {fileInfo.TypeDescription}\n\n";
                    
                    // 对于VFP文件提供特殊的解决建议
                    if (fileInfo.Version == 0x30 || fileInfo.Version == 0x31 || fileInfo.Version == 0x32)
                    {
                        errorMessage += "Visual FoxPro文件解决方案：\n";
                        errorMessage += "1. 推荐方法：使用Visual FoxPro打开文件，执行以下命令：\n";
                        errorMessage += "   USE your_file.dbf\n";
                        errorMessage += "   COPY TO new_file.dbf TYPE FOXPRO2X\n";
                        errorMessage += "   （这会将文件转换为兼容格式）\n\n";
                        errorMessage += "2. 替代方案：\n";
                        errorMessage += "   - 使用DBF Viewer Plus等工具转换格式\n";
                        errorMessage += "   - 导出为CSV格式后重新导入\n";
                        errorMessage += "   - 安装VFP ODBC驱动程序\n\n";
                    }
                    else
                    {
                        errorMessage += "建议解决方案：\n";
                        errorMessage += "1. 使用DBF工具（如DBF Viewer Plus、Visual FoxPro、LibreOffice Calc等）打开此文件\n";
                        errorMessage += "2. 将文件另存为 dBASE III/IV 或 FoxPro 格式\n";
                        errorMessage += "3. 重新导入转换后的文件\n\n";
                    }
                    
                    errorMessage += "支持的DBF类型：dBASE II/III/IV/V, FoxPro 2.x 等主流格式";
                    
                    throw new NotSupportedException(errorMessage);
                }

                // 检查是否为预检查发现的不支持类型
                if (!fileInfo.IsSupported)
                {
                    string errorMessage = $"不支持的DBF文件类型: {fileInfo.TypeDescription} (版本: 0x{fileInfo.Version:X2})\n\n";
                    errorMessage += "建议解决方案：\n";
                    errorMessage += "1. 使用DBF工具（如DBF Viewer Plus、Visual FoxPro、LibreOffice Calc等）打开此文件\n";
                    errorMessage += "2. 将文件另存为以下支持的格式之一：\n";
                    errorMessage += "   - dBASE III (.dbf)\n";
                    errorMessage += "   - dBASE IV (.dbf)\n";
                    errorMessage += "   - FoxPro 2.x (.dbf)\n";
                    errorMessage += "3. 重新导入转换后的文件\n\n";
                    errorMessage += $"文件信息：\n";
                    errorMessage += $"- 记录数: {fileInfo.RecordCount}\n";
                    errorMessage += $"- 文件大小: {new FileInfo(fileName).Length} 字节\n";
                    errorMessage += $"- 最后修改: {fileInfo.LastModifyYear}/{fileInfo.LastModifyMonth:D2}/{fileInfo.LastModifyDay:D2}";

                    throw new NotSupportedException(errorMessage);
                }

                // 其他错误直接抛出
                throw;
            }
        }

        /// <summary>
        /// 异步从DBF读取文件到DataTable
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <param name="progress">进度回调</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>DataTable对象</returns>
        public static async Task<DataTable> DBFToDataTableAsync(string fileName, IProgress<(int current, int total, string message)> progress = null, CancellationToken cancellationToken = default)
        {
            // 检查文件是否存在
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            // 首先尝试使用 NDbfReader（对 Visual FoxPro 支持更好），但传入正确的编码
            try
            {
                return await NDbfUtil.ReadDBFAsyncWithEncoding(fileName, GetDBFFileEncoding(fileName), progress, cancellationToken);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"NDbfReader 异步读取失败，尝试使用 FastDBF: {ex.Message}");
                // 如果 NDbfReader 失败，继续使用原有的 FastDBF 逻辑
                try
                {
                    return await Task.Run(() => ReadWithFastDBF(fileName), cancellationToken);
                }
                catch (Exception fastDbfEx)
                {
                    System.Diagnostics.Debug.WriteLine($"FastDBF 也异步读取失败: {fastDbfEx.Message}");
                    // 如果都失败，继续原有的详细检查逻辑
                }
            }

            // 获取详细的DBF文件信息
            DBFFileInfo fileInfo;
            try
            {
                fileInfo = GetDBFFileInfo(fileName);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"无法读取DBF文件信息: {ex.Message}", ex);
            }

            // 使用FileShare.ReadWrite允许其他进程读取文件
            using (FileStream fs = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                return await Task.Run(() => {
                    // 先尝试直接读取，如果失败再进行详细的类型检查
                    try
                    {
                        // 获取文件编码
                        Encoding encoding = GetDBFFileEncoding(fileName);
                        // 返回的结果集
                        DataTable dt = new DataTable();
                        dt.TableName = Path.GetFileNameWithoutExtension(fileName);

                        progress?.Report((0, 100, "正在打开文件..."));

                        // 获取 dbf 文件对象
                        DbfFile dbf = new DbfFile(encoding);
                        // 使用文件流打开DBF文件
                        dbf.Open(fs);

                        progress?.Report((10, 100, "正在读取表结构..."));

                        // 创建 DataTable 的列
                        DbfHeader dh = dbf.Header;
                        for (int index = 0; index < dh.ColumnCount; index++)
                        {
                            dt.Columns.Add(dh[index].Name);

                            // 检查是否取消
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        progress?.Report((20, 100, "正在读取数据..."));

                        return ReadDbfRecords(dbf, dt, progress, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        // 如果直接读取失败，检查是否为不支持的类型
                        if (ex.Message.Contains("Unsupported DBF reader Type"))
                        {
                            // 提取类型编号
                            var match = System.Text.RegularExpressions.Regex.Match(ex.Message, @"Type (\d+)");
                            string typeNumber = match.Success ? match.Groups[1].Value : "未知";
                            
                            string errorMessage = $"不支持的DBF文件类型 (Type {typeNumber}): {fileInfo.TypeDescription}\n\n";
                            errorMessage += "建议解决方案：\n";
                            errorMessage += "1. 使用DBF工具（如DBF Viewer Plus、Visual FoxPro、LibreOffice Calc等）打开此文件\n";
                            errorMessage += "2. 将文件另存为 dBASE III/IV 或 FoxPro 格式\n";
                            errorMessage += "3. 重新导入转换后的文件\n\n";
                            errorMessage += "支持的DBF类型：dBASE II/III/IV/V, FoxPro 2.x 等主流格式";
                            
                            throw new NotSupportedException(errorMessage);
                        }

                        // 检查是否为预检查发现的不支持类型
                        if (!fileInfo.IsSupported)
                        {
                            string errorMessage = $"不支持的DBF文件类型: {fileInfo.TypeDescription} (版本: 0x{fileInfo.Version:X2})\n\n";
                            errorMessage += "建议解决方案：\n";
                            errorMessage += "1. 使用DBF工具（如DBF Viewer Plus、Visual FoxPro、LibreOffice Calc等）打开此文件\n";
                            errorMessage += "2. 将文件另存为以下支持的格式之一：\n";
                            errorMessage += "   - dBASE III (.dbf)\n";
                            errorMessage += "   - dBASE IV (.dbf)\n";
                            errorMessage += "   - FoxPro 2.x (.dbf)\n";
                            errorMessage += "3. 重新导入转换后的文件\n\n";
                            errorMessage += $"文件信息：\n";
                            errorMessage += $"- 记录数: {fileInfo.RecordCount}\n";
                            errorMessage += $"- 文件大小: {new FileInfo(fileName).Length} 字节\n";
                            errorMessage += $"- 最后修改: {fileInfo.LastModifyYear}/{fileInfo.LastModifyMonth:D2}/{fileInfo.LastModifyDay:D2}";

                            throw new NotSupportedException(errorMessage);
                        }

                        // 记录错误信息
                        System.Diagnostics.Debug.WriteLine($"DBF读取错误: {ex.Message}");
                        throw; // 重新抛出其他异常
                    }
                }, cancellationToken);
            }
        }

        /// <summary>
        /// 读取DBF记录到DataTable
        /// </summary>
        private static DataTable ReadDbfRecords(DbfFile dbf, DataTable dt, IProgress<(int current, int total, string message)> progress = null, CancellationToken cancellationToken = default)
        {

            try
            {
                // 预读取总记录数
                int totalRecords = 0;
                while (dbf.Read(totalRecords) != null) {
                    totalRecords++;
                    // 每100条记录检查一次是否取消
                    if (totalRecords % 100 == 0 && cancellationToken != default)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }

                // 重新读取数据
                // 加载数据到 DataTable 里
                int i = 0;
                int batchSize = 1000; // 批量处理大小

                // 预分配内存以提高性能
                dt.BeginLoadData();

                while (i < totalRecords) {
                    // 批量处理数据
                    int endBatch = Math.Min(i + batchSize, totalRecords);

                    for (int recordIndex = i; recordIndex < endBatch; recordIndex++)
                    {
                        // 获取记录
                        DbfRecord record = dbf.Read(recordIndex);
                        if (record == null) continue;

                        // 将该行数据放到 DataRow 里
                        DataRow dr = dt.NewRow();
                        Object[] objs = new object[record.ColumnCount];
                        for (int index = 0; index < record.ColumnCount; index++)
                        {
                            objs[index] = record[index];
                        }

                        dr.ItemArray = objs;
                        dt.Rows.Add(dr);
                    }

                    i = endBatch;

                    // 报告进度
                    if (progress != null)
                    {
                        int progressValue = 20 + (int)((float)i / totalRecords * 80);
                        progress.Report((progressValue, 100, $"正在读取数据... {i}/{totalRecords}"));
                    }

                    // 检查是否取消
                    if (cancellationToken != default)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }

                dt.EndLoadData();
            }
            finally
            {
                dbf.Close();
            }
            return dt;
        }

        public static void DataTableToDBF(string initFile, string fileName, DataTable dt) {
            // 设置默认编码为 GBK 以获得更好的中文支持
            Encoding encoding = GetEncoding("GBK");
            // 获取一个 DBF 文件对象
            DbfFile dbf = new DbfFile(encoding);
            dbf.Open(initFile, FileMode.OpenOrCreate);
            DbfHeader initHeader = dbf.Header;

            // 如果文件存在, 需要删除文件
            if (File.Exists(fileName))
            {
                File.Delete(fileName);
            }

            dbf.Open(fileName, FileMode.OpenOrCreate);
            // 创建 DBF 文件的结构
            dbf.Header.Unlock();
            for (int i = 0; i < initHeader.ColumnCount; i++)
            {
                DbfColumn initC = initHeader[i];
                dbf.Header.AddColumn(initC);
            }

            // 读取 DataTable 写入到 DBF 文件中
            foreach(DataRow dr in dt.Rows)
            {
                // 将 DataRow 里的数据封装到 DbfRecord 里面
                DbfRecord record = new DbfRecord(dbf.Header);
                foreach(DataColumn dc in dt.Columns)
                {
                    try
                    {
                        record[dc.ColumnName] = dr[dc.ColumnName].ToString();
                    } catch
                    {
                        continue;
                    }
                }

                dbf.Write(record, true);
            }

            // 一定要 Close 才会把数据完全写入到 DBF 文件中
            dbf.Close();

        }

        public static void DataTableToDBF(string fileName, DataTable dt)
        {
            DataTableToDBF(fileName, dt, null, default);
        }

        /// <summary>
        /// 异步将DataTable导出为DBF文件
        /// </summary>
        /// <param name="fileName">输出文件路径</param>
        /// <param name="dt">数据表</param>
        /// <param name="progress">进度回调</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns></returns>
        public static async Task DataTableToDBFAsync(string fileName, DataTable dt, IProgress<(int current, int total, string message)> progress = null, CancellationToken cancellationToken = default)
        {
            await Task.Run(() => DataTableToDBF(fileName, dt, progress, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// 将DataTable导出为DBF文件
        /// </summary>
        private static void DataTableToDBF(string fileName, DataTable dt, IProgress<(int current, int total, string message)> progress = null, CancellationToken cancellationToken = default)
        {
            progress?.Report((0, 100, "准备导出文件..."));

            // 确保文件句柄正确释放
            DbfFile dbf = null;

            try
            {
                // 如果文件存在, 需要删除文件
                if (File.Exists(fileName))
                {
                    // 尝试删除文件，如果被占用则等待一会再试
                    int retryCount = 0;
                    bool deleted = false;

                    while (!deleted && retryCount < 3)
                    {
                        try
                        {
                            File.Delete(fileName);
                            deleted = true;
                        }
                        catch (IOException)
                        {
                            retryCount++;
                            if (retryCount >= 3) throw; // 重试多次后还是失败，抛出异常

                            // 等待一会再试
                            Thread.Sleep(100);
                        }
                    }
                }

                progress?.Report((10, 100, "创建文件结构..."));

                // 设置默认编码为 GBK 以获得更好的中文支持
                Encoding encoding = GetEncoding("GBK");
                // 获取一个 DBF 文件对象
                dbf = new DbfFile(encoding);

                // 使用FileShare.None确保文件不被其他进程访问
                using (FileStream fs = new FileStream(fileName, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    dbf.Open(fs);

                    // 创建 DBF 文件的结构
                    foreach (DataColumn dc in dt.Columns) {
                        dbf.Header.AddColumn(new DbfColumn(dc.ColumnName, DbfColumn.DbfColumnType.Character, 255, 0));

                        // 检查是否取消
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    progress?.Report((20, 100, "写入数据..."));

                    // 读取 DataTable 写入到 DBF 文件中
                    int totalRows = dt.Rows.Count;
                    int batchSize = 1000; // 批量处理大小

                    for (int i = 0; i < totalRows; i += batchSize)
                    {
                        int endBatch = Math.Min(i + batchSize, totalRows);

                        for (int rowIndex = i; rowIndex < endBatch; rowIndex++)
                        {
                            DataRow dr = dt.Rows[rowIndex];
                            // 将 DataRow 里的数据封装到 DbfRecord 里面
                            DbfRecord record = new DbfRecord(dbf.Header);
                            foreach (DataColumn dc in dt.Columns)
                            {
                                try
                                {
                                    string value = dr[dc.ColumnName]?.ToString() ?? "";
                                    // 如果包含中文字符，确保使用正确的编码
                                    if (ContainsChinese(value))
                                    {
                                        // 确保中文字符串能正确写入到GB2312编码的DBF文件
                                        // 由于 FastDBF 库在写入时会自动处理编码转换，我们只需要确保字符串是正确的
                                        record[dc.ColumnName] = value;
                                    }
                                    else
                                    {
                                        record[dc.ColumnName] = value;
                                    }
                                }
                                catch
                                {
                                    continue;
                                }
                            }

                            dbf.Write(record, true);
                        }

                        // 报告进度
                        if (progress != null)
                        {
                            int progressValue = 20 + (int)((float)endBatch / totalRows * 80);
                            progress.Report((progressValue, 100, $"写入数据... {endBatch}/{totalRows}"));
                        }

                        // 检查是否取消
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    progress?.Report((100, 100, "完成"));

                    // 在关闭文件流前先关闭DBF文件
                    dbf.Close();
                }
            }
            catch (OperationCanceledException)
            {
                // 如果操作被取消，删除可能创建的不完整文件
                if (File.Exists(fileName))
                {
                    try { File.Delete(fileName); } catch { }
                }
                throw; // 重新抛出异常
            }
            catch (Exception ex)
            {
                // 记录错误信息
                System.Diagnostics.Debug.WriteLine($"DBF写入错误: {ex.Message}");

                // 如果出错，删除可能创建的不完整文件
                if (File.Exists(fileName))
                {
                    try { File.Delete(fileName); } catch { }
                }

                throw; // 重新抛出异常
            }
            finally
            {
                // 确保关闭DBF文件
                if (dbf != null)
                {
                    try { dbf.Close(); } catch { }
                }
            }

        }

        /// <summary>
        /// 将数据表写入到DBF文件中
        /// </summary>
        /// <param name="dt">DataTable</param>
        /// <param name="fileName">文件名称</param>
        static void WriteToDbf(DataTable dt, string fileName)
        {
            System.Diagnostics.Debug.WriteLine("Writing to: " + fileName + " ...");

            //连接字符串
            string sConn =
                "Provider=Microsoft.Jet.OLEDB.4.0; " +
                "Data Source=" + System.IO.Directory.GetCurrentDirectory() + "; " +
                "Extended Properties=dBASE IV;";
            OleDbConnection conn = new OleDbConnection(sConn);
            conn.Open();

            try
            {
                //如果存在同名文件则先删除
                if (File.Exists(fileName))
                {
                    System.Diagnostics.Debug.WriteLine("Delete file: " + fileName + " ...");
                    File.Delete(fileName);
                }

                OleDbCommand cmd;

                //建立新表
                StringBuilder sbCreate = new StringBuilder();
                sbCreate.Append("CREATE TABLE " + fileName + " (");
                for (int i = 0; i < dt.Columns.Count; i++)
                {
                    sbCreate.Append(dt.Columns[i].ColumnName);
                    sbCreate.Append(" char(25)");
                    if (i != dt.Columns.Count - 1)
                    {
                        sbCreate.Append(", ");
                    }
                    else
                    {
                        sbCreate.Append(')');
                    }
                }

                System.Diagnostics.Debug.WriteLine("\nCreating Table ...");
                System.Diagnostics.Debug.WriteLine(sbCreate.ToString());
                cmd = new OleDbCommand(sbCreate.ToString(), conn);
                cmd.ExecuteNonQuery();

                //插入各行
                StringBuilder sbInsert = new StringBuilder();
                foreach (DataRow dr in dt.Rows)
                {
                    sbInsert.Clear();
                    sbInsert.Append("INSERT INTO " + fileName + " (");
                    for (int i = 0; i < dt.Columns.Count; i++)
                    {
                        sbInsert.Append(dt.Columns[i].ColumnName);
                        if (i != dt.Columns.Count - 1)
                        {
                            sbInsert.Append(", ");
                        }
                    }
                    sbInsert.Append(") VALUES (");
                    for (int i = 0; i < dt.Columns.Count; i++)
                    {
                        sbInsert.Append("'" + dr[i].ToString() + "'");
                        if (i != dt.Columns.Count - 1)
                        {
                            sbInsert.Append(", ");
                        }
                    }
                    sbInsert.Append(')');

                    System.Diagnostics.Debug.WriteLine("\nInserting lines ...");
                    System.Diagnostics.Debug.WriteLine(sbInsert.ToString());
                    cmd = new OleDbCommand(sbInsert.ToString(), conn);
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }

            conn.Close();
        }

        /// <summary>
        /// 获取DBF文件详细信息，包括版本和类型描述
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>DBF文件信息</returns>
        public static DBFFileInfo GetDBFFileInfo(string fileName)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            using (var fs = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length < 32) // DBF文件头至少32字节
                {
                    throw new InvalidDataException("DBF文件太小，可能已损坏");
                }

                var buffer = new byte[32];
                fs.Read(buffer, 0, 32);

                var info = new DBFFileInfo
                {
                    Version = buffer[0],
                    LastModifyYear = (byte)(buffer[1] + 1900),
                    LastModifyMonth = buffer[2],
                    LastModifyDay = buffer[3],
                    RecordCount = BitConverter.ToInt32(buffer, 4),
                    HeaderLength = BitConverter.ToUInt16(buffer, 8),
                    RecordLength = BitConverter.ToUInt16(buffer, 10)
                };

                info.TypeDescription = GetDBFTypeDescription(info.Version);
                info.IsSupported = IsDBFTypeSupported(info.Version);
                
                return info;
            }
        }

        /// <summary>
        /// 获取DBF类型描述
        /// </summary>
        /// <param name="version">版本字节</param>
        /// <returns>类型描述</returns>
        public static string GetDBFTypeDescription(byte version)
        {
            return version switch
            {
                0x02 => "dBASE II",
                0x03 => "dBASE III without memo",
                0x04 => "dBASE IV without memo",
                0x05 => "dBASE V without memo",
                0x07 => "Visual Objects 1.x",
                0x30 => "Visual FoxPro 3.0",
                0x31 => "Visual FoxPro with AutoIncrement field",
                0x32 => "Visual FoxPro with Varchar field",
                0x43 => "dBASE IV SQL table files, no memo",
                0x63 => "dBASE IV SQL system files, no memo",
                0x83 => "dBASE III+ with memo",
                0x8B => "dBASE IV with memo",
                0x8E => "dBASE IV with SQL table",
                0xF5 => "FoxPro 2.x with memo",
                0xFB => "FoxPro without memo",
                _ => $"未知类型 (0x{version:X2})"
            };
        }

        /// <summary>
        /// 检查DBF类型是否被当前库支持
        /// </summary>
        /// <param name="version">版本字节</param>
        /// <returns>是否支持</returns>
        public static bool IsDBFTypeSupported(byte version)
        {
            // 扩展支持的DBF类型 - 包括FastDBF库支持的所有主流格式
            var supportedTypes = new byte[] 
            { 
                0x02, // dBASE II
                0x03, // dBASE III without memo
                0x04, // dBASE IV without memo
                0x05, // dBASE V without memo
                0x07, // Visual Objects 1.x
                0x30, // Visual FoxPro 3.0 (有限支持)
                0x31, // Visual FoxPro with AutoIncrement field
                0x32, // Visual FoxPro with Varchar field
                0x43, // dBASE IV SQL table files, no memo
                0x63, // dBASE IV SQL system files, no memo
                0x83, // dBASE III+ with memo
                0x8B, // dBASE IV with memo
                0x8E, // dBASE IV with SQL table
                0xF5, // FoxPro 2.x with memo
                0xFB  // FoxPro without memo
            };

            return Array.Exists(supportedTypes, t => t == version);
        }

        /// <summary>
        /// 检查DBF类型是否被FastDBF库支持 (更严格的检查)
        /// </summary>
        /// <param name="version">版本字节</param>
        /// <returns>是否支持</returns>
        public static bool IsFastDBFSupported(byte version)
        {
            // 这些是FastDBF库明确支持的类型
            var fastDBFSupportedTypes = new byte[] 
            { 
                0x02, // dBASE II
                0x03, // dBASE III without memo
                0x04, // dBASE IV without memo
                0x05, // dBASE V without memo
                0x83, // dBASE III+ with memo
                0x8B, // dBASE IV with memo
                0xF5, // FoxPro 2.x with memo
                0xFB  // FoxPro without memo
            };

            return Array.Exists(fastDBFSupportedTypes, t => t == version);
        }

        /// <summary>
        /// 尝试使用原生DBF读取器读取不支持的DBF文件
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>DataTable对象</returns>
        public static DataTable TryReadUnsupportedDBF(string fileName)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            var fileInfo = GetDBFFileInfo(fileName);
            
            // 如果是支持的类型，直接使用正常方法
            if (fileInfo.IsSupported)
            {
                return DBFToDataTable(fileName);
            }

            // 对于不支持的类型，尝试使用自定义实现
            try
            {
                return ReadUnsupportedDBFWithTDbfTable(fileName);
            }
            catch (Exception ex)
            {
                string errorMessage = $"无法读取不支持的DBF文件类型: {fileInfo.TypeDescription} (版本: 0x{fileInfo.Version:X2})\n\n";
                errorMessage += $"错误详情: {ex.Message}\n\n";
                errorMessage += "建议解决方案：\n";
                errorMessage += "1. 使用专业DBF工具转换文件格式：\n";
                errorMessage += "   - DBF Viewer Plus\n";
                errorMessage += "   - Visual FoxPro\n";
                errorMessage += "   - LibreOffice Calc\n";
                errorMessage += "   - DBF Commander\n";
                errorMessage += "2. 将文件另存为 dBASE III/IV 格式\n";
                errorMessage += "3. 或者转换为 CSV/Excel 格式后重新导入";
                
                throw new NotSupportedException(errorMessage, ex);
            }
        }

        /// <summary>
        /// 使用TDbfTable尝试读取不支持的DBF文件
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>DataTable对象</returns>
        private static DataTable ReadUnsupportedDBFWithTDbfTable(string fileName)
        {
            try
            {
                using (var dbfTable = new TDbfTable(fileName))
                {
                    if (dbfTable.Table != null && dbfTable.Table.Rows.Count > 0)
                    {
                        return dbfTable.Table.Copy();
                    }
                    else
                    {
                        throw new InvalidDataException("无法读取DBF文件数据或文件为空");
                    }
                }
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"使用备用方法读取DBF文件失败: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 获取推荐的DBF转换工具信息
        /// </summary>
        /// <returns>转换工具信息</returns>
        public static string GetDBFConversionToolsInfo()
        {
            return @"推荐的DBF文件转换工具：

=== 库升级建议 ===
考虑升级到更强大的DBF处理库：
1. NDbfReader (推荐)
   - Install-Package NDbfReader
   - 支持更多DBF格式
   - 更好的性能

2. DbfDataReader
   - Install-Package DbfDataReader
   - 现代化的API设计
   - 支持异步操作

3. FastDBF.Core
   - Install-Package FastDBF.Core
   - FastDBF的.NET Core版本
   - 更好的跨平台支持

=== 转换工具 ===

1. 免费工具：
   - LibreOffice Calc (https://www.libreoffice.org/)
     支持打开和另存为多种DBF格式
   
   - DBF Viewer 2000 (免费版)
     专业的DBF查看和编辑工具

2. 商业工具：
   - DBF Viewer Plus
     功能强大的DBF编辑器
   
   - Visual FoxPro (微软)
     原生支持各种DBF格式

3. 在线转换：
   - convertio.co
   - online-convert.com
   
转换步骤：
1. 使用上述工具打开您的DBF文件
2. 选择 '另存为' 或 'Export'
3. 选择目标格式：dBASE III 或 dBASE IV
4. 保存文件并重新导入到本程序";
        }

        /// <summary>
        /// 获取Visual FoxPro文件转换指南
        /// </summary>
        /// <returns>转换指南文本</returns>
        public static string GetVFPConversionGuide()
        {
            return @"Visual FoxPro (VFP) 文件转换指南：

=== 推荐方法（如果有Visual FoxPro） ===
1. 打开Visual FoxPro
2. 执行以下命令：
   USE C:\path\to\your_file.dbf
   COPY TO C:\path\to\new_file.dbf TYPE FOXPRO2X
   
   这会将VFP 3.0格式转换为兼容的FoxPro 2.x格式

=== 免费工具转换方法 ===
1. DBF Viewer 2000 (免费版)
   - 下载地址：http://www.dbf2002.com/
   - 支持多种DBF格式转换

2. LibreOffice Calc
   - 下载地址：https://www.libreoffice.org/
   - 可以打开VFP文件并另存为其他格式

3. DBF Commander (免费版)
   - 支持批量转换DBF文件

=== 商业工具 ===
1. DBF Viewer Plus
   - 功能最强大的DBF编辑器
   - 支持所有DBF格式

2. Visual FoxPro ODBC Driver
   - 可以通过ODBC连接读取VFP文件

=== 在线转换工具 ===
1. convertio.co
2. online-convert.com

=== 如果以上方法都无效 ===
1. 将VFP文件导出为CSV格式
2. 使用Excel打开CSV文件
3. 通过本工具将Excel转换为DBF格式

=== 技术说明 ===
Visual FoxPro 3.0使用的DBF格式(Type 48/0x30)包含了一些
特殊的字段类型和结构，不完全兼容标准的dBASE格式。
建议转换为dBASE III/IV或FoxPro 2.x格式以获得最佳兼容性。";
        }

        /// <summary>
        /// 检测并建议VFP文件的处理方案
        /// </summary>
        /// <param name="fileName">VFP文件路径</param>
        /// <returns>处理建议</returns>
        public static string GetVFPHandlingSuggestion(string fileName)
        {
            try
            {
                var fileInfo = GetDBFFileInfo(fileName);
                var fileSize = new FileInfo(fileName).Length;
                
                string suggestion = $"检测到Visual FoxPro文件：{fileInfo.TypeDescription}\n\n";
                suggestion += $"文件信息：\n";
                suggestion += $"- 文件大小：{fileSize:N0} 字节\n";
                suggestion += $"- 记录数：{fileInfo.RecordCount:N0}\n";
                suggestion += $"- 记录长度：{fileInfo.RecordLength} 字节\n";
                suggestion += $"- 头部长度：{fileInfo.HeaderLength} 字节\n\n";
                
                if (fileSize < 1024 * 1024) // 小于1MB
                {
                    suggestion += "推荐处理方案（文件较小）：\n";
                    suggestion += "1. 使用DBF Viewer 2000打开并另存为dBASE IV格式\n";
                    suggestion += "2. 或使用LibreOffice Calc打开并导出为Excel格式\n";
                }
                else if (fileSize < 10 * 1024 * 1024) // 小于10MB
                {
                    suggestion += "推荐处理方案（中等文件）：\n";
                    suggestion += "1. 使用Visual FoxPro转换（如果可用）\n";
                    suggestion += "2. 使用DBF Viewer Plus进行批量转换\n";
                }
                else // 大文件
                {
                    suggestion += "推荐处理方案（大文件）：\n";
                    suggestion += "1. 优先使用Visual FoxPro命令行转换\n";
                    suggestion += "2. 考虑分批处理或使用专业工具\n";
                    suggestion += "3. 避免使用在线转换工具\n";
                }
                
                return suggestion;
            }
            catch (Exception ex)
            {
                return $"无法分析文件：{ex.Message}\n\n请参考通用VFP转换指南。";
            }
        }

        /// <summary>
        /// 智能检测DBF文件是否可读取
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>检测结果</returns>
        public static (bool canRead, string message, DBFFileInfo fileInfo) CanReadDBFFile(string fileName)
        {
            if (!File.Exists(fileName))
            {
                return (false, "DBF文件不存在", null);
            }

            try
            {
                var fileInfo = GetDBFFileInfo(fileName);
                
                // 首先检查是否为明确支持的类型
                if (IsFastDBFSupported(fileInfo.Version))
                {
                    return (true, $"支持的DBF类型: {fileInfo.TypeDescription}", fileInfo);
                }
                
                // 检查是否为扩展支持的类型
                if (IsDBFTypeSupported(fileInfo.Version))
                {
                    return (true, $"可能支持的DBF类型: {fileInfo.TypeDescription}，将尝试读取", fileInfo);
                }

                // 对于未知类型，尝试通过实际读取来判断
                try
                {
                    using (var fs = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var encoding = GetDBFFileEncoding(fileName);
                        var dbf = new DbfFile(encoding);
                        dbf.Open(fs);
                        
                        // 如果能成功打开并读取头部信息，说明可能支持
                        var header = dbf.Header;
                        dbf.Close();
                        
                        return (true, $"检测到可读取的DBF文件: {fileInfo.TypeDescription}", fileInfo);
                    }
                }
                catch (Exception ex)
                {
                    return (false, $"不支持的DBF文件类型: {fileInfo.TypeDescription} - {ex.Message}", fileInfo);
                }
            }
            catch (Exception ex)
            {
                return (false, $"无法读取DBF文件信息: {ex.Message}", null);
            }
        }

        /// <summary>
        /// 专门用于读取Visual FoxPro文件的方法
        /// </summary>
        /// <param name="fileName">DBF文件路径</param>
        /// <returns>DataTable对象</returns>
        public static DataTable ReadVisualFoxProDBF(string fileName)
        {
            if (!File.Exists(fileName))
            {
                throw new FileNotFoundException($"DBF文件不存在: {fileName}");
            }

            var fileInfo = GetDBFFileInfo(fileName);
            
            // 检查是否为Visual FoxPro格式
            if (fileInfo.Version != 0x30 && fileInfo.Version != 0x31 && fileInfo.Version != 0x32)
            {
                throw new ArgumentException($"此方法仅支持Visual FoxPro格式文件，当前文件类型：{fileInfo.TypeDescription}");
            }

            // 尝试多种方法读取VFP文件
            Exception lastException = null;

            // 方法1：尝试使用FastDBF强制读取
            try
            {
                return ForceReadWithFastDBF(fileName);
            }
            catch (Exception ex)
            {
                lastException = ex;
                System.Diagnostics.Debug.WriteLine($"FastDBF读取失败: {ex.Message}");
            }

            // 方法2：尝试使用自定义TDbfTable读取
            try
            {
                return ReadUnsupportedDBFWithTDbfTable(fileName);
            }
            catch (Exception ex)
            {
                lastException = ex;
                System.Diagnostics.Debug.WriteLine($"TDbfTable读取失败: {ex.Message}");
            }

            // 方法3：尝试使用OleDb读取（如果系统支持）
            try
            {
                return ReadWithOleDb(fileName);
            }
            catch (Exception ex)
            {
                lastException = ex;
                System.Diagnostics.Debug.WriteLine($"OleDb读取失败: {ex.Message}");
            }

            // 所有方法都失败，抛出异常
            string errorMessage = $"无法读取Visual FoxPro文件: {fileInfo.TypeDescription}\n\n";
            errorMessage += $"最后的错误: {lastException?.Message}\n\n";
            errorMessage += "建议解决方案：\n";
            errorMessage += "1. 使用Visual FoxPro或其他专业工具打开文件\n";
            errorMessage += "2. 将文件另存为dBASE III/IV格式\n";
            errorMessage += "3. 导出为CSV格式后重新导入\n";
            errorMessage += "4. 使用VFP ODBC驱动程序";

            throw new NotSupportedException(errorMessage, lastException);
        }

        /// <summary>
        /// 强制使用FastDBF读取，忽略版本检查
        /// </summary>
        private static DataTable ForceReadWithFastDBF(string fileName)
        {
            try
            {
                // 获取文件编码
                Encoding encoding = GetDBFFileEncoding(fileName);
                
                // 返回的结果集
                DataTable dt = new DataTable();
                dt.TableName = Path.GetFileNameWithoutExtension(fileName);
                
                // 获取 dbf 文件对象
                DbfFile dbf = new DbfFile(encoding);
                
                // 尝试强制打开文件 - 使用 FileStream 方式，可能更兼容
                using (var fs = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    dbf.Open(fs);
    
                    // 创建 DataTable 的列
                    DbfHeader dh = dbf.Header;
                    for (int index = 0; index < dh.ColumnCount; index++)
                    {
                        dt.Columns.Add(dh[index].Name);
                    }
    
                    return ReadDbfRecords(dbf, dt);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"FastDBF 强制读取失败: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 使用OleDb读取DBF文件（作为备用方案）
        /// </summary>
        private static DataTable ReadWithOleDb(string fileName)
        {
            string directory = Path.GetDirectoryName(fileName);
            string fileNameOnly = Path.GetFileName(fileName);
            
            // 连接字符串 - 尝试不同的Provider
            string[] connectionStrings = {
                $"Provider=Microsoft.Jet.OLEDB.4.0;Data Source={directory};Extended Properties=dBASE IV;",
                $"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={directory};Extended Properties=dBASE IV;",
                $"Provider=vfpoledb;Data Source={fileName};Collating Sequence=machine;"
            };

            foreach (string connStr in connectionStrings)
            {
                try
                {
                    using (var connection = new OleDbConnection(connStr))
                    {
                        connection.Open();
                        
                        string sql = $"SELECT * FROM [{fileNameOnly}]";
                        using (var adapter = new OleDbDataAdapter(sql, connection))
                        {
                            DataTable dt = new DataTable();
                            dt.TableName = Path.GetFileNameWithoutExtension(fileName);
                            adapter.Fill(dt);
                            return dt;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"OleDb连接失败 ({connStr}): {ex.Message}");
                    continue;
                }
            }
            
            throw new NotSupportedException("无法通过OleDb读取文件，可能缺少相应的驱动程序");
        }

        /// <summary>
        /// DBF文件信息类
        /// </summary>
        public class DBFFileInfo
        {
            public byte Version { get; set; }
            public byte LastModifyYear { get; set; }
            public byte LastModifyMonth { get; set; }
            public byte LastModifyDay { get; set; }
            public int RecordCount { get; set; }
            public ushort HeaderLength { get; set; }
            public ushort RecordLength { get; set; }
            public string TypeDescription { get; set; }
            public bool IsSupported { get; set; }
        }

        #region DBF 文件头
        public class TDbfHeader
        {
            public const int HeaderSize = 32;
            public sbyte Version;
            public byte LastModifyYear;
            public byte LastModifyMonth;
            public byte LastModifyDay;
            public int RecordCount;
            public ushort HeaderLength;
            public ushort RecordLength;
            public byte[] Reserved = new byte[16];
            public sbyte TableFlag;
            public sbyte CodePageFlag;
            public byte[] Reserved2 = new byte[2];
        }
        #endregion

        #region DBF 字段
        public class TDbfField
        {
            public const int FieldSize = 32;
            public byte[] NameBytes = new byte[11];  // 字段名称
            public byte TypeChar;
            public byte Length;
            public byte Precision;
            public byte[] Reserved = new byte[2];
            public sbyte DbaseivID;
            public byte[] Reserved2 = new byte[10];
            public sbyte ProductionIndex;

            public bool IsString
            {
                get
                {
                    if (TypeChar == 'C')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsMoney
            {
                get
                {
                    if (TypeChar == 'Y')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsNumber
            {
                get
                {
                    if (TypeChar == 'N')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsFloat
            {
                get
                {
                    if (TypeChar == 'F')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsDate
            {
                get
                {
                    if (TypeChar == 'D')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsTime
            {
                get
                {
                    if (TypeChar == 'T')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsDouble
            {
                get
                {
                    if (TypeChar == 'B')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsInt
            {
                get
                {
                    if (TypeChar == 'I')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsLogic
            {
                get
                {
                    if (TypeChar == 'L')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsMemo
            {
                get
                {
                    if (TypeChar == 'M')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public bool IsGeneral
            {
                get
                {
                    if (TypeChar == 'G')
                    {
                        return true;
                    }

                    return false;
                }
            }

            public Type FieldType
            {
                get
                {
                    if (this.IsString == true)
                    {
                        return typeof(string);
                    }
                    else if (this.IsMoney == true || this.IsNumber == true || this.IsFloat == true)
                    {
                        return typeof(decimal);
                    }
                    else if (this.IsDate == true || this.IsTime == true)
                    {
                        return typeof(System.DateTime);
                    }
                    else if (this.IsDouble == true)
                    {
                        return typeof(double);
                    }
                    else if (this.IsInt == true)
                    {
                        return typeof(System.Int32);
                    }
                    else if (this.IsLogic == true)
                    {
                        return typeof(bool);
                    }
                    else if (this.IsMemo == true)
                    {
                        return typeof(string);
                    }
                    else if (this.IsMemo == true)
                    {
                        return typeof(string);
                    }
                    else
                    {
                        return typeof(string);
                    }
                }
            }

            public string GetFieldName()
            {
                return GetFieldName(System.Text.Encoding.Default);
            }

            public string GetFieldName(System.Text.Encoding encoding)
            {
                string fieldName = encoding.GetString(NameBytes);
                int i = fieldName.IndexOf('\0');
                if (i > 0)
                {
                    return fieldName.Substring(0, i).Trim();
                }

                return fieldName.Trim();
            }
        }
        #endregion

        #region DBF 记录
        public class TDbfTable : IDisposable
        {
            private const byte DeletedFlag = 0x2A;
            // odbc中空日期对应的转换日期
            private DateTime NullDateTime = new DateTime(1899, 12, 30);

            private string _dbfFileName = null;

            private System.Text.Encoding _encoding = System.Text.Encoding.Default;
            private System.IO.FileStream _fileStream = null;
            private System.IO.BinaryReader _binaryReader = null;

            private bool _isFileOpened;
            private byte[] _recordBuffer;
            private int _fieldCount = 0;

            private TDbfHeader _dbfHeader = null;
            private TDbfField[] _dbfFields;
            private System.Data.DataTable _dbfTable = null;

            public TDbfTable(string fileName)
            {
                this._dbfFileName = fileName.Trim();
                try
                {
                    // 默认编码格式
                    // System.Diagnostics.Debug.WriteLine("文件编码：" + GetDBFFileEncoding(fileName));
                    this._encoding = GetDBFFileEncoding(fileName);
                    this.OpenDbfFile();
                }
                finally
                {
                    this.CloseFileStream();
                }
            }

            public TDbfTable(string fileName, string encodingName)
            {
                this._dbfFileName = fileName.Trim();
                this._encoding = GetEncoding(encodingName);
                try
                {
                    this.OpenDbfFile();
                }
                finally
                {
                    this.CloseFileStream();
                }
            }

            void System.IDisposable.Dispose()
            {
                this.Dispose(true);  // TODO:  添加 DBFFile.System.IDisposable.Dispose 实现
            }

            protected virtual void Dispose(bool disposing)
            {
                if (disposing == true)
                {
                    this.Close();
                }
            }

            public void Close()
            {
                this.CloseFileStream();

                _recordBuffer = null;
                _dbfHeader = null;
                _dbfFields = null;

                _isFileOpened = false;
                _fieldCount = 0;
            }

            private void CloseFileStream()
            {
                if (_fileStream != null)
                {
                    _fileStream.Close();
                    _fileStream = null;
                }

                if (_binaryReader != null)
                {
                    _binaryReader.Close();
                    _binaryReader = null;
                }
            }

            private void OpenDbfFile()
            {
                this.Close();

                if (string.IsNullOrEmpty(_dbfFileName) == true)
                {
                    throw new Exception("filename is empty or null.");
                }

                if (System.IO.File.Exists(_dbfFileName) == false)
                {
                    throw new Exception(this._dbfFileName + " does not exist.");
                }

                try
                {
                    this.GetFileStream();
                    this.ReadHeader();
                    this.ReadFields();
                    this.GetRecordBufferBytes();
                    this.CreateDbfTable();
                    this.GetDbfRecords();
                }
                catch (Exception e)
                {
                    this.Close();
                    throw e;
                }
            }

            public void GetFileStream()
            {
                try
                {
                    this._fileStream = File.Open(this._dbfFileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                    this._binaryReader = new BinaryReader(this._fileStream, _encoding);
                    this._isFileOpened = true;
                }
                catch
                {
                    throw new Exception("fail to read  " + this._dbfFileName + ".");
                }
            }

            private void ReadHeader()
            {
                this._dbfHeader = new TDbfHeader();

                try
                {
                    this._dbfHeader.Version = this._binaryReader.ReadSByte();
                    this._dbfHeader.LastModifyYear = this._binaryReader.ReadByte();
                    this._dbfHeader.LastModifyMonth = this._binaryReader.ReadByte();
                    this._dbfHeader.LastModifyDay = this._binaryReader.ReadByte();
                    this._dbfHeader.RecordCount = this._binaryReader.ReadInt32();
                    this._dbfHeader.HeaderLength = this._binaryReader.ReadUInt16();
                    this._dbfHeader.RecordLength = this._binaryReader.ReadUInt16();
                    this._dbfHeader.Reserved = this._binaryReader.ReadBytes(16);
                    this._dbfHeader.TableFlag = this._binaryReader.ReadSByte();
                    this._dbfHeader.CodePageFlag = this._binaryReader.ReadSByte();
                    this._dbfHeader.Reserved2 = this._binaryReader.ReadBytes(2);

                    this._fieldCount = GetFieldCount();

                    System.Diagnostics.Debug.WriteLine($"RecordLength: {this._dbfHeader.RecordLength}");
                    System.Diagnostics.Debug.WriteLine($"HeaderLength: {this._dbfHeader.HeaderLength}");
                    System.Diagnostics.Debug.WriteLine($"RecordCount: {this._dbfHeader.RecordCount}");
                    System.Diagnostics.Debug.WriteLine($"FieldCount: {this._fieldCount}");
                }
                catch
                {
                    throw new Exception("fail to read file header.");
                }
            }

            private int GetFieldCount()
            {
                // 由于有些dbf文件的文件头最后有附加区段，但是有些文件没有，在此使用笨方法计算字段数目
                // 就是测试每一个存储字段结构区域的第一个字节的值，如果不为0x0D，表示存在一个字段
                // 否则从此处开始不再存在字段信息
                int fCount = (this._dbfHeader.HeaderLength - TDbfHeader.HeaderSize - 1) / TDbfField.FieldSize;

                int actualCount = 0;
                for (int k = 0; k < fCount; k++)
                {
                    _fileStream.Seek(TDbfHeader.HeaderSize + k * TDbfField.FieldSize, SeekOrigin.Begin);
                    byte flag = this._binaryReader.ReadByte();

                    if (flag != 0x0D)  // 如果不是0x0D，表示字段存在
                    {
                        actualCount++;
                    }
                    else
                    {
                        break;
                    }
                }

                System.Diagnostics.Debug.WriteLine($"Actual FieldCount: {actualCount}");

                return actualCount;
            }

            private void ReadFields()
            {
                _dbfFields = new TDbfField[_fieldCount];

                try
                {
                    _fileStream.Seek(TDbfHeader.HeaderSize, SeekOrigin.Begin);
                    for (int k = 0; k < _fieldCount; k++)
                    {
                        this._dbfFields[k] = new TDbfField();
                        this._dbfFields[k].NameBytes = this._binaryReader.ReadBytes(11);
                        this._dbfFields[k].TypeChar = this._binaryReader.ReadByte();

                        this._binaryReader.ReadBytes(4);  // 保留, 源代码是读 UInt32()给 Offset

                        this._dbfFields[k].Length = this._binaryReader.ReadByte();
                        this._dbfFields[k].Precision = this._binaryReader.ReadByte();
                        this._dbfFields[k].Reserved = this._binaryReader.ReadBytes(2);
                        this._dbfFields[k].DbaseivID = this._binaryReader.ReadSByte();
                        this._dbfFields[k].Reserved2 = this._binaryReader.ReadBytes(10);
                        this._dbfFields[k].ProductionIndex = this._binaryReader.ReadSByte();
                    }
                }
                catch
                {
                    throw new Exception("fail to read field information.");
                }
            }

            private void GetRecordBufferBytes()
            {
                this._recordBuffer = new byte[this._dbfHeader.RecordLength];

                System.Diagnostics.Debug.WriteLine($"Allocating RecordBuffer of length: {this._dbfHeader.RecordLength}");

                if (this._recordBuffer == null)
                {
                    throw new Exception("fail to allocate memory.");
                }
            }

            private void CreateDbfTable()
            {
                if (_dbfTable != null)
                {
                    _dbfTable.Clear();
                    _dbfTable = null;
                }

                _dbfTable = new System.Data.DataTable();
                _dbfTable.TableName = this.TableName;

                for (int k = 0; k < this._fieldCount; k++)
                {
                    System.Data.DataColumn col = new System.Data.DataColumn();
                    string colText = this._dbfFields[k].GetFieldName(_encoding);

                    if (string.IsNullOrEmpty(colText) == true)
                    {
                        throw new Exception("the " + (k + 1) + "th column name is null.");
                    }

                    col.ColumnName = colText;
                    col.Caption = colText;
                    col.DataType = this._dbfFields[k].FieldType;
                    // col.MaxLength = this._dbfFields[k].Length;
                    _dbfTable.Columns.Add(col);
                    // System.Diagnostics.Debug.WriteLine($"字段名：{colText}, 字段类型：{col.DataType}, 字段长度：{this._dbfFields[k].Length}, 字段值：{Convert.ToString(tmp)}");
                }
            }

            public void GetDbfRecords()
            {
                try
    {
        this._fileStream.Seek(this._dbfHeader.HeaderLength, SeekOrigin.Begin);

        for (int k = 0; k < this.RecordCount; k++)
        {
            if (ReadRecordBuffer(k) != DeletedFlag)
            {
                System.Data.DataRow row = _dbfTable.NewRow();
                for (int i = 0; i < this._fieldCount; i++)
                {
                    row[i] = this.GetFieldValue(i);
                }
                _dbfTable.Rows.Add(row);
            }
        }
    }
    catch (ArgumentOutOfRangeException e)
    {
        throw new Exception("参数超出范围。", e);
    }
    catch (Exception ex)
    {
        throw new Exception("获取 DBF 表时失败。", ex);
    }
            }

            private byte ReadRecordBuffer(int recordIndex)
            {
                try
                {
                    byte deleteFlag = this._binaryReader.ReadByte();  // 删除标志
                    int bytesToRead = this._dbfHeader.RecordLength - 1;

                    System.Diagnostics.Debug.WriteLine($"读取记录 {recordIndex}，需要读取的字节数：{bytesToRead}");

                    if (bytesToRead <= 0)
                    {
                        throw new Exception($"记录长度无效（RecordLength: {this._dbfHeader.RecordLength}），无法读取数据。");
                    }

                    this._recordBuffer = this._binaryReader.ReadBytes(bytesToRead);  // 读取记录数据

                    if (this._recordBuffer.Length != bytesToRead)
                    {
                        throw new Exception($"实际读取字节数与预期不符：预期 {bytesToRead}，实际 {this._recordBuffer.Length}。");
                    }

                    return deleteFlag;
                }
                catch (Exception ex)
                {
                    throw new Exception($"读取记录缓冲区时发生错误：{ex.Message}", ex);
                }
            }

            private string GetFieldValue(int fieldIndex)
            {
                string fieldValue = null;

                int offset = 0;
                for (int i = 0; i < fieldIndex; i++)
                {
                    offset += _dbfFields[i].Length;
                }

                // 确保 offset 和 Length 合法
                if (offset < 0 || offset + _dbfFields[fieldIndex].Length > this._recordBuffer.Length)
                {
                    throw new ArgumentOutOfRangeException($"Field index {fieldIndex} has invalid offset or length.");
                }

                byte[] tmp = CopySubBytes(this._recordBuffer, offset, this._dbfFields[fieldIndex].Length);


                if (this._dbfFields[fieldIndex].IsInt == true)
                {
                    int val = System.BitConverter.ToInt32(tmp, 0);
                    fieldValue = val.ToString();
                }
                else if (this._dbfFields[fieldIndex].IsDouble == true)
                {
                    double val = System.BitConverter.ToDouble(tmp, 0);
                    fieldValue = val.ToString();
                }
                else if (this._dbfFields[fieldIndex].IsMoney == true)
                {
                    long val = System.BitConverter.ToInt64(tmp, 0);  // 将字段值放大10000倍，变成long型存储，然后缩小10000倍。
                    fieldValue = ((decimal)val / 10000).ToString();
                }
                else if (this._dbfFields[fieldIndex].IsDate == true)
                {
                    DateTime date = ToDate(tmp);
                    fieldValue = date.ToString();

                }
                else if (this._dbfFields[fieldIndex].IsTime == true)
                {
                    DateTime time = ToTime(tmp);
                    fieldValue = time.ToString();

                }
                else
                {
                   //  System.Diagnostics.Debug.WriteLine($"编码：{this._encoding}, 字段名：{this._dbfFields[fieldIndex].GetFieldName(_encoding)}, 字段类型：{this._dbfFields[fieldIndex].FieldType}, 字段长度：{this._dbfFields[fieldIndex].Length}, 字段值：{Convert.ToString(tmp)}");
                    fieldValue = this._encoding.GetString(tmp);
                }

                fieldValue = fieldValue.Trim();

                // 如果本字段类型是数值相关型，进一步处理字段值
                if (this._dbfFields[fieldIndex].IsNumber == true || this._dbfFields[fieldIndex].IsFloat == true)    // N - 数值型, F - 浮点型
                {
                    if (fieldValue.Length == 0)
                    {
                        fieldValue = "0";
                    }
                    else if (fieldValue == ".")
                    {
                        fieldValue = "0";
                    }
                    else
                    {
                        decimal val = 0;

                        if (decimal.TryParse(fieldValue, out val) == false)  // 将字段值先转化为Decimal类型然后再转化为字符串型，消除类似“.000”的内容, 如果不能转化则为0
                        {
                            val = 0;
                        }

                        fieldValue = val.ToString();
                    }
                }
                else if (this._dbfFields[fieldIndex].IsLogic == true)    // L - 逻辑型
                {
                    if (fieldValue != "T" && fieldValue != "Y")
                    {
                        fieldValue = "false";
                    }
                    else
                    {
                        fieldValue = "true";
                    }
                }
                else if (this._dbfFields[fieldIndex].IsDate == true || this._dbfFields[fieldIndex].IsTime == true)   // D - 日期型  T - 日期时间型
                {
                    // 暂时不做任何处理
                }

                return fieldValue;
            }

            private static byte[] CopySubBytes(byte[] buf, int startIndex, long length)
            {
                if (startIndex >= buf.Length)
                {
                    throw new ArgumentOutOfRangeException("startIndex");
                }

                if (length == 0)
                {
                    throw new ArgumentOutOfRangeException("length", "length must be great than 0.");
                }

                if (length > buf.Length - startIndex)
                {
                    length = buf.Length - startIndex;  // 子数组的长度超过从startIndex起到buf末尾的长度时，修正为剩余长度
                }

                byte[] target = new byte[length];
                Array.Copy(buf, startIndex, target, 0, length);
                return target;
            }

            private DateTime ToDate(byte[] buf)
            {
                if (buf.Length != 8)
                {
                    throw new ArgumentException("date array length must be 8.", "buf");
                }

                string dateStr = System.Text.Encoding.ASCII.GetString(buf).Trim();
                if (dateStr.Length < 8)
                {
                    return NullDateTime;
                }

                int year = int.Parse(dateStr.Substring(0, 4));
                int month = int.Parse(dateStr.Substring(4, 2));
                int day = int.Parse(dateStr.Substring(6, 2));

                return new DateTime(year, month, day);
            }

            private DateTime ToTime(byte[] buf)
            {
                if (buf.Length != 8)
                {
                    throw new ArgumentException("time array length must be 8.", "buf");
                }

                try
                {
                    byte[] tmp = CopySubBytes(buf, 0, 4);
                    tmp.Initialize();
                    int days = System.BitConverter.ToInt32(tmp, 0);  // ( ToInt32(tmp); // 获取天数

                    tmp = CopySubBytes(buf, 4, 4);  // 获取毫秒数
                    int milliSeconds = System.BitConverter.ToInt32(tmp, 0);  // ToInt32(tmp);

                    if (days == 0 && milliSeconds == 0)
                    {
                        return NullDateTime;
                    }

                    int seconds = milliSeconds / 1000;
                    int milli = milliSeconds % 1000;  // vfp实际上没有毫秒级, 是秒转换来的, 测试时发现2秒钟转换为1999毫秒的情况
                    if (milli > 0)
                    {
                        seconds += 1;
                    }

                    DateTime date = DateTime.MinValue;  // 在最小日期时间的基础上添加刚获取的天数和秒数，得到日期字段数值
                    date = date.AddDays(days - 1721426);
                    date = date.AddSeconds(seconds);

                    return date;
                }
                catch
                {
                    return new DateTime();
                }
            }

            public string TableName
            {
                get { return System.IO.Path.GetFileNameWithoutExtension(this._dbfFileName); }
            }

            public System.Text.Encoding Encoding
            {
                get { return this._encoding; }
            }

            public int RecordLength
            {
                get
                {
                    if (this.IsFileOpened == false)
                    {
                        return 0;
                    }

                    return this._dbfHeader.RecordLength;
                }
            }

            public int FieldCount
            {
                get
                {
                    if (this.IsFileOpened == false)
                    {
                        return 0;
                    }

                    return this._dbfFields.Length;
                }
            }

            public int RecordCount
            {
                get
                {
                    if (this.IsFileOpened == false || this._dbfHeader == null)
                    {
                        return 0;
                    }

                    return this._dbfHeader.RecordCount;
                }
            }

            public bool IsFileOpened
            {
                get
                {
                    return this._isFileOpened;
                }
            }

            public System.Data.DataTable Table
            {
                get
                {
                    if (_isFileOpened == false)
                    {
                        return null;
                    }
                    return _dbfTable;
                }
            }

            public TDbfField[] DbfFields
            {
                get
                {
                    if (_isFileOpened == false)
                    {
                        return null;
                    }

                    return _dbfFields;
                }
            }
        }
        #endregion
    }
}
