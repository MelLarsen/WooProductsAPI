# WooCommerce Product Sync Console (.NET)

Sync products from SQL Server to WooCommerce in batches, including WordPress media
image uploads and DB web ID updates.

## Features
- Reads pending products from SQL Server (e.g. `ITEMMASTER` where `WEBPROID IS NULL`)
- Uploads product images to WordPress Media (`/wp-json/wp/v2/media`)
- Creates products in WooCommerce in batch (`/wp-json/wc/v3/products/batch`)
- Writes created WooCommerce product IDs back to SQL Server (`WEBPROID`)
- Basic retry logic + logging

## Requirements
- .NET (6/7/8)
- SQL Server access
- WordPress user with permission to upload media
  - Recommended: WordPress *Application Password*
- WooCommerce REST API keys (Consumer Key/Secret) with write permissions

## Setup
1. Clone the repo
2. Create configuration (do not commit secrets):
   - Copy `appsettings.example.json` to `appsettings.json`
   - Fill in your values
3. Ensure your WordPress user has access to upload media
4. Run the console app

## Configuration
This project expects:
- SQL connection string
- WordPress base URL for media uploads
- WooCommerce base URL for batch product creation
- WordPress credentials (Application Password)
- WooCommerce consumer key + secret

> Never commit real credentials. Use environment variables or local `appsettings.json`.

## Notes / Troubleshooting
- If media upload returns 401/403, verify:
  - WordPress Application Password is used
  - user role/capabilities allow uploads (`upload_files`)
  - security plugins / WAF are not blocking REST auth headers
- If product creation fails, log the status code and response body from WooCommerce.

## License
MIT