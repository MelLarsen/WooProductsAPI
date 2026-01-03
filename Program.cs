using Microsoft.Data.SqlClient;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace AddProductsConsole
{
    internal class Program
    {
        #region Configuration

        private const string ConnectionString =
            @"Server=(localdb)\Local;Database=WDS_Prod_Test;Integrated Security=True;TrustServerCertificate=True;";

        private const string WordpressImgBaseUrl =
            "https://uberhost.co.za/wp-json/wp/v2/media";

        private const string WooCommerceBaseUrl =
            "https://uberhost.co.za/wp-json/wc/v3/products/batch";

        // WordPress Basic Authentication (for media uploads)
        private const string WordPressUsername = "mellarsen";
        private const string WordPressPassword = "XX3B JUX3 7lyJ JCCL gBtK ltJL";

        // WooCommerce API Authentication (for product operations)
        private const string WooCommerceConsumerKey = "ck_469b03491da87511a7c0396f4cf3d8d9e5a3e62a";
        private const string WooCommerceConsumerSecret = "cs_8981dd9d2f70f795a780e40ec968a35289ce4a7a";

        private const string NoImgLocalPath = @"C:\WDS_Test\Images\NO_IMAGE.jpg";
        private const string NoImgWebUrl =
            "http://localhost/wp-content/uploads/no-image.jpg";

        private const string LogFolder = @"E:\_corefiles\Own\Dev Projects\Woocommerce Product Creation API\WooProductsAPI\WooProductsAPI\Logs";

        #endregion

        #region Main Entry Point

        private static async Task Main()
        {
            PrintHeader();
            Directory.CreateDirectory(LogFolder);

            var logPath = Path.Combine(
                LogFolder,
                $"log_Products_{DateTime.Now:yyyy-MM-dd-HH-mm}.log"
            );

            Console.WriteLine($"📁 Log file: {logPath}");
            Console.WriteLine();

            await using var log = new StreamWriter(
                new FileStream(
                    logPath,
                    FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.Read
                )
            )
            {
                AutoFlush = true
            };

            // ✅ FIXED: Use authenticated HTTP client
            using var http = CreateAuthenticatedHttpClient();

            log.WriteLine(
                $"{DateTime.Now:yyyyMMdd_HHmmss} | Process Start - AddProducts"
            );
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine(
                $"✓ Process started at {DateTime.Now:yyyy-MM-dd HH:mm:ss}"
            );
            Console.ResetColor();
            Console.WriteLine();

            try
            {
                await RunAddProducts(http, log);

                log.WriteLine($"{DateTime.Now:yyyyMMdd_HHmmss} | Process End OK");
                PrintSuccessFooter();
            }
            catch (Exception ex)
            {
                log.WriteLine("FATAL: " + ex);
                PrintErrorFooter(ex);
            }

            Console.WriteLine();
            Console.WriteLine("Press any key to exit...");
            Console.ReadKey();
        }

        #endregion

        #region Core Logic

        private static async Task RunAddProducts(
            HttpClient clientAddProd,
            StreamWriter log
        )
        {
            Console.WriteLine("🔌 Connecting to database...");
            await using var dbConn = new SqlConnection(ConnectionString);
            await dbConn.OpenAsync();

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"✓ Connected to: {dbConn.DataSource}");
            Console.WriteLine($"✓ Database: {dbConn.Database}");
            Console.ResetColor();
            Console.WriteLine();

            bool doRepeat = true;
            int loopCount = 1;
            int totalProcessed = 0;

            // Keep cache across batches to prevent duplicate uploads
            var imageCache = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase
            );

            while (doRepeat)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"═══════════════ BATCH {loopCount} ═══════════════");
                Console.ResetColor();

                log.WriteLine($"Batch {loopCount}: Building SQL command");
                Console.WriteLine("📊 Querying database for products...");

                await using var cmd = dbConn.CreateCommand();
                cmd.CommandText = GetProductQuery();

                await using var dr = await cmd.ExecuteReaderAsync();

                if (!dr.HasRows)
                {
                    log.WriteLine($"Batch {loopCount}: No Data Found. Done.");
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.WriteLine("ℹ No more products to process.");
                    Console.ResetColor();
                    doRepeat = false;
                    break;
                }

                log.WriteLine($"Batch {loopCount}: Data Returned");
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("✓ Products found!");
                Console.ResetColor();
                Console.WriteLine();

                var jsonOutput = new StringBuilder();
                jsonOutput.Append("{\"create\":[");

                int recSent = 0;

                while (await dr.ReadAsync())
                {
                    try
                    {
                        var product = ExtractProductData(dr);
                        Console.WriteLine($"📦 Processing: {product.ItemNo}");
                        Console.WriteLine($"   Name: {product.ItemDesc}");
                        Console.WriteLine($"   Price: R {product.BasePrice:N2}");
                        Console.WriteLine($"   Category ID: {product.WebCatId}");

                        // Upload image first (Artifakt requirement)
                        Console.Write("   🖼️  Image: ");
                        var imgUrl = await GetOrUploadImage(
                            clientAddProd,
                            product.PicLocation,
                            imageCache,
                            log
                        );

                        // Build product JSON *** ERROR HERE 
                        var jsonItem = BuildProductJson(product, imgUrl);
                        jsonOutput.Append(jsonItem);
                        recSent++;
                        totalProcessed++;

                        log.WriteLine(
                            $"{product.ItemNo} | {product.ItemDesc} - added to payload"
                        );
                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"   ✓ Added to payload");
                        Console.ResetColor();
                        Console.WriteLine();
                    }
                    catch (Exception ex)
                    {
                        log.WriteLine("Row error: " + ex.Message);
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine($"   ✗ Error: {ex.Message}");
                        Console.ResetColor();
                        Console.WriteLine();
                    }
                }

                await dr.CloseAsync();

                RemoveTrailingComma(jsonOutput);
                jsonOutput.Append("]}");

                log.WriteLine(
                    $"Batch {loopCount}: Dispatching create payload (count={recSent})"
                );
                Console.WriteLine($"🚀 Sending {recSent} product(s) to WooCommerce...");

                // ✅ FIXED: Added useWordPressAuth parameter (false for WooCommerce)
                var responseText = await PostWithRetry(
                    clientAddProd,
                    WooCommerceBaseUrl,
                    jsonOutput.ToString(),
                    log,
                    useWordPressAuth: false
                );

                log.WriteLine($"Batch {loopCount}: Products created on website");
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("✓ Products created on website!");
                Console.ResetColor();
                Console.WriteLine();

                Console.WriteLine("💾 Saving product IDs to database...");
                SaveWebIdsToDb(dbConn, responseText, recSent, log);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("✓ Database updated!");
                Console.ResetColor();
                Console.WriteLine();

                loopCount++;
            }

            await dbConn.CloseAsync();

            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(
                $"📊 Summary: {totalProcessed} total product(s) processed across {loopCount - 1} batch(es)"
            );
            Console.ResetColor();
        }

        #endregion

        #region Data Models

        private class ProductData
        {
            public string ItemNo { get; set; }
            public string ItemDesc { get; set; }
            public string WebCatId { get; set; }
            public string PicLocation { get; set; }
            public string TechInfo { get; set; }
            public decimal BasePrice { get; set; }
        }

        #endregion

        #region Database Operations

        private static string GetProductQuery()
        {
            return
                "SELECT TOP 1 "
                + "IM.ITEMNO, "
                + "REPLACE(REPLACE(IC.[DESC], '\\', '\\\\'), '\"', '\\\"') AS ITEMDESC, "
                + "IMC.WEBCATID, IM.PICLOCATION, IM.TECHINFO, IM.WEBPROID, "
                + "ICP.DPRICETYPE, ICP.UNITPRICE, ICP.CONVERSION, "
                + "(ICP.UNITPRICE / ICP.CONVERSION) AS BASEPRICE "
                + "FROM dbo.ITEMMASTER IM "
                + "JOIN dbo.ICITEM IC ON IM.ITEMNO = IC.ITEMNO "
                + "JOIN dbo.ITEMCATEGORIES IMC ON IMC.CATID = IM.STKCATEGORY "
                + "JOIN dbo.ICPRICP ICP ON IM.ITEMNO = ICP.ITEMNO "
                + "WHERE IM.WEBPROID IS NULL "
                + "AND ICP.DPRICETYPE = 1 "
                + "AND ICP.PRICELIST = 'DEF' "
                + "AND IC.INACTIVE = 0 "
                + "AND IC.ALLOWONWEB = 1;";
        }

        private static ProductData ExtractProductData(SqlDataReader dr)
        {
            return new ProductData
            {
                ItemNo = dr["ITEMNO"]?.ToString()?.Trim() ?? "",
                ItemDesc = dr["ITEMDESC"]?.ToString()?.Trim() ?? "",
                WebCatId = dr["WEBCATID"]?.ToString() ?? "",
                PicLocation = dr["PICLOCATION"]?.ToString() ?? "",
                TechInfo = dr["TECHINFO"]?.ToString()?.Trim() ?? "",
                BasePrice = (decimal)dr["BASEPRICE"]
            };
        }

        private static void SaveWebIdsToDb(
            SqlConnection dbConn,
            string createResponseJson,
            int recSent,
            StreamWriter log
        )

        {
            var parsed = JObject.Parse(createResponseJson);

            for (int x = 0; x < recSent; x++)
            {
                var webProIdStr = parsed["create"]?[x]?["id"]?.ToString();
                var skuNo = parsed["create"]?[x]?["sku"]?.ToString();

                if (
                    string.IsNullOrWhiteSpace(webProIdStr)
                    || string.IsNullOrWhiteSpace(skuNo)
                )
                    continue;

                if (!int.TryParse(webProIdStr, out var webProId))
                {
                    log.WriteLine(
                        $"WARN: Could not parse id '{webProIdStr}' for sku '{skuNo}'"
                    );
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine(
                        $"   ⚠ Warning: Could not parse ID for SKU '{skuNo}'"
                    );
                    Console.ResetColor();
                    continue;
                }

                using var cmd = dbConn.CreateCommand();
                cmd.CommandText =
                    "UPDATE dbo.ITEMMASTER SET WEBPROID = @WebProId WHERE ITEMNO = @SkuNo";
                cmd.Parameters.AddWithValue("@WebProId", webProId);
                cmd.Parameters.AddWithValue("@SkuNo", skuNo);
                cmd.ExecuteNonQuery();

                log.WriteLine($"{skuNo} - WEBPROID saved: {webProId}");
                Console.WriteLine($"   ✓ {skuNo} - Web Product ID: {webProId}");
            }
        }

        #endregion

        #region Image Processing

        private static async Task<string> GetOrUploadImage(
            HttpClient client,
            string picLocation,
            Dictionary<string, string> imageCache,
            StreamWriter log
        )
        {
            if (imageCache.TryGetValue(picLocation, out var cachedUrl))
            {
                log.WriteLine($"Using cached image URL: '{picLocation}' => '{cachedUrl}'");
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine("Using cached image");
                Console.ResetColor();
                return cachedUrl;
            }

            var filePath = CheckImg(picLocation);
            Console.WriteLine($"Uploading '{Path.GetFileName(filePath)}'...");

            var fileBytes = await File.ReadAllBytesAsync(filePath);

            HttpResponseMessage imgResp = null;
            string imgJson = null;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                // IMPORTANT: new content each attempt (prevents disposed content errors)
                using var content = new MultipartFormDataContent();
                using var fileContent = new ByteArrayContent(fileBytes);

                // Optional but nice: set content type if you know it
                // fileContent.Headers.ContentType =
                //     new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");

                content.Add(fileContent, "file", Path.GetFileName(filePath));

                using var request = CreateAuthenticatedRequest(
                    HttpMethod.Post,
                    WordpressImgBaseUrl,
                    content,
                    useWordPressAuth: true
                );

                imgResp = await client.SendAsync(request);

                if (imgResp.StatusCode == HttpStatusCode.Created)
                {
                    imgJson = await imgResp.Content.ReadAsStringAsync();
                    break;
                }

                if (attempt < 3)
                {
                    Console.WriteLine($"      ⚠ Upload attempt {attempt} failed, retrying...");
                }
            }

            if (imgResp?.StatusCode != HttpStatusCode.Created)
            {
                var respBody = imgResp == null
                    ? "<no response>"
                    : await imgResp.Content.ReadAsStringAsync();

                log.WriteLine(
                    $"Image upload failed. Status={imgResp?.StatusCode}. Body={respBody}"
                );

                throw new Exception(
                    $"Failed to upload image to WordPress media endpoint. " +
                    $"Status={imgResp?.StatusCode}. Body={respBody}"
                );
            }

            var parsedImg = JObject.Parse(imgJson);
            var imgUrl = (string)parsedImg["source_url"] ?? "";

            imageCache[picLocation] = imgUrl;
            log.WriteLine($"Uploaded image: '{picLocation}' => '{imgUrl}'");

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("      ✓ Uploaded successfully");
            Console.ResetColor();

            return imgUrl;
        }

        private static string CheckImg(string imgPath)
        {
            if (string.IsNullOrWhiteSpace(imgPath) || !File.Exists(imgPath))
                return NoImgLocalPath;

            return imgPath;
        }

        private static string NoFilePathCheck(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return NoImgWebUrl;

            return url;
        }

        #endregion

        #region Product JSON Building

        private static string BuildProductJson(ProductData product, string imgUrl)
        {
            return
                "{"
                + $"\"name\":\"{product.ItemDesc}\","
                + "\"type\":\"simple\","
                + $"\"regular_price\":\"{RegPriceRoundOff(product.BasePrice)}\","
                + $"\"description\":\"{GetTechInfo(product.TechInfo)}\","
                + $"\"sku\":\"{product.ItemNo}\","
                + $"\"categories\":[{{\"id\":\"{product.WebCatId}\"}}],"
                + $"\"images\":[{{\"src\":\"{NoFilePathCheck(imgUrl)}\"}}]"
                + "},";
        }

        private static string GetTechInfo(string techInfoPath)
        {
            const string DefaultMessage =
                "No Technical Information is currently available for this item.";

            if (string.IsNullOrWhiteSpace(techInfoPath))
                return DefaultMessage;

            if (
                !File.Exists(techInfoPath)
                || !techInfoPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            )
                return DefaultMessage;

            var text = File.ReadAllText(techInfoPath);

            text = text
                .Replace("•", "&#8226;")
                .Replace("�", "&#8226;")
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\t", "    ")
                .Replace("\n", "\\n")
                .Replace("\r", "");

            return text;
        }

        #endregion

        #region HTTP Operations

        private static HttpClient CreateAuthenticatedHttpClient()
        {
            var client = new HttpClient();

            // Add custom header
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "X-Internal-Call",
                "true"
            );

            return client;
        }

        private static HttpRequestMessage CreateAuthenticatedRequest(
            HttpMethod method,
            string url,
            HttpContent content = null,
            bool useWordPressAuth = false
        )
        {
            var request = new HttpRequestMessage(method, url);

            if (content != null)
                request.Content = content;

            // Choose authentication based on endpoint
            var authToken = useWordPressAuth
                ? Convert.ToBase64String(
                      Encoding.ASCII.GetBytes(
                          $"{WordPressUsername}:{WordPressPassword}"
                      )
                  )
                : Convert.ToBase64String(
                      Encoding.ASCII.GetBytes(
                          $"{WooCommerceConsumerKey}:{WooCommerceConsumerSecret}"
                      )
                  );

            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Basic",
                    authToken
                );

            request.Headers.TryAddWithoutValidation("X-Internal-Call", "true");

            return request;
        }

        // ✅ FIXED: Removed duplicate, kept only the version with useWordPressAuth parameter
        private static async Task<string> PostWithRetry(
            HttpClient client,
            string url,
            string json,
            StreamWriter log,
            bool useWordPressAuth = false
        )
        {
            const int MaxAttempts = 3;
            const int DelaySeconds = 30;

            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                using var body = new StringContent(
                    json,
                    Encoding.UTF8,
                    "application/json"
                );

                using var request = CreateAuthenticatedRequest(
                    HttpMethod.Post,
                    url,
                    body,
                    useWordPressAuth
                );

                var resp = await client.SendAsync(request);
                var txt = await resp.Content.ReadAsStringAsync();

                if (resp.IsSuccessStatusCode)
                    return txt;

                log.WriteLine(
                    $"POST failed {resp.StatusCode} attempt {attempt}/{MaxAttempts}"
                );
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine(
                    $"   ⚠ POST failed ({resp.StatusCode}) - Attempt {attempt}/{MaxAttempts}"
                );
                Console.ResetColor();

                if (attempt < MaxAttempts)
                {
                    Console.WriteLine(
                        $"   ⏳ Waiting {DelaySeconds} seconds before retry..."
                    );
                    await Task.Delay(TimeSpan.FromSeconds(DelaySeconds));
                }
            }

            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("   ✗ All retry attempts exhausted!");
            Console.ResetColor();
            throw new Exception($"Retry limit exceeded for POST: {url}");
        }

        #endregion

        #region Utility Methods

        private static void RemoveTrailingComma(StringBuilder sb)
        {
            for (int i = sb.Length - 1; i >= 0; i--)
            {
                if (sb[i] == ',')
                {
                    sb.Remove(i, 1);
                    return;
                }

                if (!char.IsWhiteSpace(sb[i]))
                    return;
            }
        }

        private static string RegPriceRoundOff(decimal inPrice)
        {
            return inPrice.ToString("N2").Replace(",", ".");
        }

        private static string CreateMd5Hash(string input)
        {
            using var md5 = MD5.Create();
            var inputBytes = Encoding.UTF8.GetBytes(input);
            var hashBytes = md5.ComputeHash(inputBytes);

            var sb = new StringBuilder();
            foreach (var b in hashBytes)
                sb.Append(b.ToString("x2"));

            return sb.ToString();
        }

        #endregion

        #region Console UI

        private static void PrintHeader()
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
            Console.WriteLine("║   WooCommerce Product Sync - Console Application         ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════════╝");
            Console.ResetColor();
            Console.WriteLine();
        }

        private static void PrintSuccessFooter()
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
            Console.WriteLine("║   ✓ Process completed successfully!                      ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════════╝");
            Console.ResetColor();
        }

        private static void PrintErrorFooter(Exception ex)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
            Console.WriteLine("║   ✗ FATAL ERROR                                          ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════════╝");
            Console.ResetColor();
            Console.WriteLine(ex);
        }

        #endregion
    }
}