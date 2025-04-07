using System;

namespace WF.DBF
{
    /// <summary>
    /// 自定义进度报告类
    /// </summary>
    public class ProgressReporter : IProgress<(int current, int total, string message)>
    {
        private readonly ProgressForm _progressForm;

        public ProgressReporter(ProgressForm progressForm)
        {
            _progressForm = progressForm;
        }

        public void Report((int current, int total, string message) value)
        {
            if (_progressForm != null && !_progressForm.IsDisposed)
            {
                try
                {
                    if (_progressForm.InvokeRequired)
                    {
                        _progressForm.Invoke(new Action(() =>
                        {
                            if (!_progressForm.IsDisposed)
                            {
                                _progressForm.SetProgress(value.current, value.total);
                                _progressForm.SetStatus(value.message);
                            }
                        }));
                    }
                    else
                    {
                        _progressForm.SetProgress(value.current, value.total);
                        _progressForm.SetStatus(value.message);
                    }
                }
                catch (ObjectDisposedException)
                {
                    // 窗体已释放，忽略
                }
                catch (InvalidOperationException)
                {
                    // 窗口句柄未创建或已销毁，忽略
                }
            }
        }
    }
}
