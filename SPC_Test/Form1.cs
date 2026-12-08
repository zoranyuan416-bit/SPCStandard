using System;
using System.Text;
using System.Windows.Forms;

namespace SPC_Test
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        private void btnQuery_Click(object sender, EventArgs e)
        {
            btnQuery.Enabled = false;
            txtResult.Text = "正在查询...";
            txtResult.Update();

            try
            {
                var serverUrl = txtServerUrl.Text.Trim().TrimEnd('/');
                var apiKey = txtApiKey.Text.Trim();
                var machineName = txtMachineName.Text.Trim();

                if (string.IsNullOrWhiteSpace(serverUrl) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(machineName))
                {
                    MessageBox.Show("请填写服务器地址、API Key 和机台号。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    txtResult.Clear();
                    return;
                }

                txtResult.Text = QuerySpcStatus(serverUrl, apiKey, machineName);
            }
            catch (Exception ex)
            {
                txtResult.Text = ex.Message;
            }
            finally
            {
                btnQuery.Enabled = true;
            }
        }

        private static string QuerySpcStatus(string serverUrl, string apiKey, string machineName)
        {
            using (var client = new SpcClient(serverUrl, apiKey))
            {
                if (!client.TryGetMachineStatusResponseByName(machineName, out var response, out var error))
                    return error;

                return FormatMachineStatus(response.Status, response.RawJson);
            }
        }

        private static string FormatMachineStatus(SpcMachineStatus status, string rawJson)
        {
            var builder = new StringBuilder();
            builder.Append(SpcClient.FormatMachineStatus(status));
            builder.AppendLine();
            builder.AppendLine("RAW RESPONSE");
            builder.AppendLine("------------");
            builder.AppendLine(rawJson);
            return builder.ToString();
        }
    }
}
