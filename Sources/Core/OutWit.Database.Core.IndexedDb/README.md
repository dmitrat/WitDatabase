# OutWit.Database.Core.IndexedDb

IndexedDB storage provider for WitDatabase - enables **Blazor WebAssembly** support.

This package allows WitDatabase to run entirely in the browser with data persisted to IndexedDB.

> **Use 12.8.0 or later.** Everything below is written around the asynchronous API, because in a
> browser there is no other kind - and from 12.0.0 to 12.7.0 that API did not reach storage.
> `BTreeConcurrentStore`, which wraps every B+Tree store, implemented each async method by calling
> the synchronous one, so a database built on this provider could be created and never written to.
> Fixed in 12.8.0 with a lock that survives a continuation resuming on another thread.

---

## Installation

```xml
<PackageReference Include="OutWit.Database.Core.IndexedDb" Version="15.1.0" />
```

Add the JavaScript files to your `index.html`:

```html
<script src="_content/OutWit.Database.Core.IndexedDb/witdb-indexeddb.js"></script>
<script src="_content/OutWit.Database.Core.IndexedDb/witdb-indexeddb-index.js"></script>
```

---

## Quick Start

### Basic Usage

```razor
@page "/database-demo"
@inject IJSRuntime JSRuntime
@using OutWit.Database.Core.Builder
@using OutWit.Database.Core.IndexedDb

<h3>Database Demo</h3>

@code {
    private WitDatabase? _db;

    protected override async Task OnInitializedAsync()
    {
        // BuildAsync, not Build: the browser answers only asynchronously
        _db = await new WitDatabaseBuilder()
            .WithIndexedDbStorage("MyAppDatabase", JSRuntime)
            .WithBTree()
            .WithTransactions()
            .BuildAsync();
    }

    private async Task SaveData()
    {
        var key = Encoding.UTF8.GetBytes("user:1");
        var value = Encoding.UTF8.GetBytes("{\"name\":\"John\"}");
        
        await _db!.PutAsync(key, value);
    }

    private async Task LoadData()
    {
        var key = Encoding.UTF8.GetBytes("user:1");
        var value = await _db!.GetAsync(key);
        
        if (value != null)
        {
            var json = Encoding.UTF8.GetString(value);
            Console.WriteLine(json);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_db != null)
        {
            await _db.DisposeAsync();
        }
    }
}
```

---

## Compatibility

### Storage Engines

| Engine | Compatible | Notes |
|--------|-----------|-------|
| B+Tree (WithBTree) | Yes | Recommended, full support |
| LSM-Tree (WithLsmTree) | No | Requires file system |
| In-Memory | Yes | No persistence |

### Features

| Feature | Compatible | Notes |
|---------|-----------|-------|
| Basic CRUD | Yes | Full support |
| Transactions | Yes | Via TransactionalStore |
| MVCC | No | See [Not in the Browser Yet](#not-in-the-browser-yet) |
| Savepoints | Yes | Full support |
| Encryption | No | See [Not in the Browser Yet](#not-in-the-browser-yet) |
| Secondary Indexes | No | See [Not in the Browser Yet](#not-in-the-browser-yet) |
| File Locking | No | Not applicable |
| WAL/Journal | No | Single-file model |

### Browsers

| Browser | Supported |
|---------|-----------|
| Chrome 80+ | Yes |
| Firefox 75+ | Yes |
| Edge 80+ | Yes |
| Safari 14+ | Yes |

---

## Not in the Browser Yet

Three features do not work with IndexedDB yet. The causes are in [KnownIssues.md](https://github.com/dmitrat/WitDatabase/blob/main/Docs/KnownIssues.md), entry 28:

| Feature | What happens |
|---------|--------------|
| Secondary indexes | `SecondaryIndexFactoryIndexedDb.CreateIndex` throws `PlatformNotSupportedException`. For an index of your own use [`IndexedDbIndexInterop`](#indexeddbindexinterop) |
| MVCC (`WithMvcc`) | Works while the data fits into one page, then a write throws `PlatformNotSupportedException`. Use `WithTransactions()` |
| Encryption | `BuildAsync` throws `InvalidOperationException` with AES-GCM and with BouncyCastle |

---

## API Reference

### WitDatabaseBuilder Extensions

```csharp
// Basic IndexedDB storage
builder.WithIndexedDbStorage(string databaseName, IJSRuntime jsRuntime)

// With custom page size
builder.WithIndexedDbStorage(string databaseName, IJSRuntime jsRuntime, int pageSize)

// Custom index database (not in the browser yet, see above)
builder.WithIndexedDbIndexes(IJSRuntime jsRuntime, string indexDatabaseName)
```

### StorageIndexedDb

```csharp
// Create storage directly
var storage = new StorageIndexedDb("DatabaseName", jsRuntime);

// Async initialization (recommended)
await storage.InitializeAsync();

// Check if database exists
bool exists = await storage.DatabaseExistsAsync();

// Properties
storage.DatabaseName    // IndexedDB database name
storage.PageSize        // Page size in bytes
storage.PageCount       // Total number of pages
storage.IsInitialized   // Whether storage is initialized
```

### SecondaryIndexFactoryIndexedDb

Not in the browser yet, see [above](#not-in-the-browser-yet).

```csharp
// Create index factory
var factory = new SecondaryIndexFactoryIndexedDb(jsRuntime, "DatabaseName");

// Create indexes
var uniqueIndex = factory.CreateIndex("idx_unique", isUnique: true);
var nonUniqueIndex = factory.CreateIndex("idx_category", isUnique: false);

// Factory properties
factory.ProviderKey  // "indexeddb"
```

### IndexedDbInterop

Low-level IndexedDB operations (advanced usage):

```csharp
var interop = new IndexedDbInterop(jsRuntime, "DatabaseName");

await interop.OpenAsync();
await interop.WritePageAsync(0, pageData);
var data = await interop.ReadPageAsync(0);
await interop.CloseAsync();
```

### IndexedDbIndexInterop

Keys and values in an object store of their own, for an index you keep yourself (advanced usage). It is
asynchronous throughout and works in the browser:

```csharp
await using var index = new IndexedDbIndexInterop(jsRuntime, "MyDatabase_indexes", "idx_email");

await index.OpenAsync();
await index.PutAsync(emailBytes, primaryKeyBytes);
var primaryKey = await index.GetAsync(emailBytes);
```

---

## Limitations

1. **No LSM-Tree Support**
   - LSM-Tree requires file system operations
   - Use B+Tree instead

2. **Single-Tab Access**
   - IndexedDB can be accessed from multiple tabs
   - But WitDatabase does not coordinate between tabs
   - Use single-tab or implement your own coordination

3. **Storage Quota**
   - Browser limits IndexedDB storage (typically 50-100MB minimum)
   - Check available quota with `navigator.storage.estimate()`

4. **Sync Operations**
   - The browser cannot wait: a sync method throws `PlatformNotSupportedException` as soon as it needs IndexedDB
   - Use `BuildAsync`, the `...Async` methods and `DisposeAsync`

---

## Error Handling

### Configuration Errors

```csharp
try
{
    var db = await new WitDatabaseBuilder()
        .WithIndexedDbStorage("MyDatabase", JSRuntime)
        .WithLsmTree()  // ERROR!
        .BuildAsync();
}
catch (InvalidOperationException ex)
{
    // "LSM-Tree uses directory-based storage and cannot use WithStorage()..."
}
```

### Page Size Mismatch

```csharp
try
{
    // First open with 4096
    var db1 = await new WitDatabaseBuilder()
        .WithIndexedDbStorage("MyDatabase", JSRuntime, pageSize: 4096)
        .WithBTree()
        .BuildAsync();
    await db1.DisposeAsync();
    
    // Try to open with different page size
    var db2 = await new WitDatabaseBuilder()
        .WithIndexedDbStorage("MyDatabase", JSRuntime, pageSize: 8192)  // ERROR!
        .WithBTree()
        .BuildAsync();
}
catch (InvalidOperationException ex)
{
    // "Database was created with page size 4096, but 8192 was requested..."
}
```

---

## Troubleshooting

### JavaScript Not Loaded

If you see errors about `witDb` or `witDbIndex` being undefined:

1. Ensure both script tags are in `index.html`
2. Make sure they are loaded before your Blazor app starts
3. Check browser console for script loading errors

### IndexedDB Not Available

```csharp
// Check if IndexedDB is available
if (window.indexedDB == null)
{
    // IndexedDB not supported or blocked
}
```

### Quota Exceeded

```csharp
try
{
    await db.PutAsync(key, largeValue);
}
catch (JSException ex) when (ex.Message.Contains("quota"))
{
    // Storage quota exceeded
    // Consider cleanup or ask user to allow more storage
}
```

---

## Performance Tips

1. **Use Async Methods**
   ```csharp
   // Preferred
   await db.PutAsync(key, value);
   
   // Throws in the browser as soon as it needs IndexedDB
   db.Put(key, value);
   ```

2. **Batch Operations**
   ```csharp
   await using var tx = await db.BeginTransactionAsync();
   foreach (var item in items)
   {
       await tx.PutAsync(item.Key, item.Value);
   }
   await tx.CommitAsync();
   ```

3. **Appropriate Page Size**
   - Default 4096 is good for small records
   - Use 8192-16384 for larger records

---

## See Also

- [OutWit.Database.Core](../OutWit.Database.Core/) - Core database library
- [OutWit.Database.Core.BouncyCastle](../OutWit.Database.Core.BouncyCastle/) - ChaCha20 encryption
- [MDN: IndexedDB](https://developer.mozilla.org/en-US/docs/Web/API/IndexedDB_API)
- [Blazor JS Interop](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/)
- [ROADMAP.md](ROADMAP.md) - Planned features

## License

Licensed under the Apache License, Version 2.0. See `LICENSE`.

## Attribution (optional)

If you use OutWit.Database.Core.IndexedDb in a product, a mention is appreciated (but not required), for example:
"Powered by WitDatabase https://witdatabase.io/".

## Trademark / Project name

"WitDatabase" and the WitDatabase logo are used to identify the official project by Dmitry Ratner.

You may:
- refer to the project name in a factual way (e.g., "built with WitDatabase");
- use the name to indicate compatibility (e.g., "WitDatabase-compatible").

You may not:
- use "WitDatabase" as the name of a fork or a derived product in a way that implies it is the official project;
- use the WitDatabase logo to promote forks or derived products without permission.
