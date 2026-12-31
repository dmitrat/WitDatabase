/**
 * WitDatabase IndexedDB Index Helper Library
 * Provides key-value operations for secondary indexes.
 * 
 * @version 1.0.0
 */

(() => {
    'use strict';

    // Connection cache
    const connectionCache = new Map();

    /**
     * Opens or creates an IndexedDB database with the specified store.
     * @param {string} databaseName - Name of the database
     * @param {string} storeName - Name of the object store
     * @returns {Promise<IDBDatabase>}
     */
    async function openDatabase(databaseName, storeName) {
        const cached = connectionCache.get(databaseName);
        if (cached && cached.db) {
            if (cached.db.objectStoreNames.contains(storeName)) {
                return cached.db;
            }
            // A new store needs a new version, and that needs this connection closed
            await closeDatabase(databaseName);
        }

        // Only the database knows its version: stores were added on earlier visits and by other tabs
        let db = await openConnection(databaseName);
        while (!db.objectStoreNames.contains(storeName)) {
            const version = db.version + 1;
            db.close();
            db = await openConnection(databaseName, version, storeName);
        }

        // Another call may have opened the database meanwhile; one connection is enough
        const other = connectionCache.get(databaseName);
        if (other && other.db.objectStoreNames.contains(storeName)) {
            db.close();
            return other.db;
        }

        connectionCache.set(databaseName, { db });
        return db;
    }

    /**
     * Opens a connection at the version the database has, or at a new version that adds a store.
     * @param {string} databaseName - Name of the database
     * @param {number} [version] - The new version
     * @param {string} [storeName] - Name of the object store the new version adds
     * @returns {Promise<IDBDatabase>}
     */
    function openConnection(databaseName, version, storeName) {
        return new Promise((resolve, reject) => {
            const request = indexedDB.open(databaseName, version);

            request.onerror = () => {
                if (request.error?.name === 'VersionError') {
                    // Somebody else has added a store first: look again at what there is now
                    resolve(openConnection(databaseName));
                    return;
                }
                reject(new Error(`Failed to open database '${databaseName}': ${request.error?.message}`));
            };

            request.onsuccess = () => {
                const db = request.result;
                // Somebody else adds a store or deletes the database, and waits until this connection is
                // closed. The next call opens a new one.
                db.onversionchange = () => {
                    if (connectionCache.get(databaseName)?.db === db) {
                        connectionCache.delete(databaseName);
                    }
                    db.close();
                };
                resolve(db);
            };

            request.onupgradeneeded = () => {
                if (storeName && !request.result.objectStoreNames.contains(storeName)) {
                    request.result.createObjectStore(storeName);
                }
            };
        });
    }

    /**
     * Closes database connection.
     * @param {string} databaseName - Name of the database
     * @returns {Promise<void>}
     */
    async function closeDatabase(databaseName) {
        const cached = connectionCache.get(databaseName);
        if (cached && cached.db) {
            connectionCache.delete(databaseName);

            // The connection is shared by everything on this page that uses the database. A call that
            // already holds it begins its transaction in the next microtask, so this waits for one: a
            // closing connection finishes the transactions it has, but refuses to begin another.
            await null;
            cached.db.close();
        }
    }

    /**
     * Compares two Uint8Arrays lexicographically.
     * @returns negative if a < b, 0 if equal, positive if a > b
     */
    function compareBytes(a, b) {
        if (!a && !b) return 0;
        if (!a) return -1;
        if (!b) return 1;
        
        const minLen = Math.min(a.length, b.length);
        for (let i = 0; i < minLen; i++) {
            if (a[i] !== b[i]) {
                return a[i] - b[i];
            }
        }
        return a.length - b.length;
    }

    /**
     * Converts byte array to base64 for use as IndexedDB key.
     */
    function bytesToKey(bytes) {
        if (!bytes || bytes.length === 0) return '';
        // Use a simple string representation for IndexedDB key
        return Array.from(bytes).map(b => String.fromCharCode(b)).join('');
    }

    /**
     * Converts key back to byte array.
     */
    function keyToBytes(key) {
        if (!key || key.length === 0) return new Uint8Array(0);
        return new Uint8Array(Array.from(key).map(c => c.charCodeAt(0)));
    }

    /**
     * Gets a value by key.
     */
    async function get(databaseName, storeName, key) {
        const db = await openDatabase(databaseName, storeName);
        const strKey = bytesToKey(key);

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readonly');
            const store = transaction.objectStore(storeName);
            const request = store.get(strKey);

            request.onerror = () => {
                reject(new Error(`Failed to get key: ${request.error?.message}`));
            };

            request.onsuccess = () => {
                const result = request.result;
                if (result !== undefined) {
                    if (result instanceof Uint8Array) {
                        resolve(result);
                    } else if (result instanceof ArrayBuffer) {
                        resolve(new Uint8Array(result));
                    } else if (Array.isArray(result)) {
                        resolve(new Uint8Array(result));
                    } else {
                        resolve(result);
                    }
                } else {
                    resolve(null);
                }
            };
        });
    }

    /**
     * Puts a key-value pair.
     */
    async function put(databaseName, storeName, key, value) {
        const db = await openDatabase(databaseName, storeName);
        const strKey = bytesToKey(key);
        const storeValue = value instanceof Uint8Array ? value : new Uint8Array(value || []);

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readwrite');
            const store = transaction.objectStore(storeName);
            const request = store.put(storeValue, strKey);

            request.onerror = () => {
                reject(new Error(`Failed to put key: ${request.error?.message}`));
            };

            transaction.oncomplete = () => {
                resolve();
            };
        });
    }

    /**
     * Deletes a key.
     */
    async function deleteKey(databaseName, storeName, key) {
        const db = await openDatabase(databaseName, storeName);
        const strKey = bytesToKey(key);

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readwrite');
            const store = transaction.objectStore(storeName);
            
            // First check if key exists
            const getRequest = store.get(strKey);
            
            getRequest.onsuccess = () => {
                if (getRequest.result === undefined) {
                    resolve(false);
                    return;
                }
                
                const deleteRequest = store.delete(strKey);
                deleteRequest.onerror = () => {
                    reject(new Error(`Failed to delete key: ${deleteRequest.error?.message}`));
                };
            };

            transaction.oncomplete = () => {
                if (getRequest.result !== undefined) {
                    resolve(true);
                }
            };

            transaction.onerror = () => {
                reject(new Error(`Transaction failed: ${transaction.error?.message}`));
            };
        });
    }

    /**
     * Deletes all keys in a range.
     */
    async function deleteRange(databaseName, storeName, startKey, endKey) {
        const db = await openDatabase(databaseName, storeName);
        const startBytes = startKey ? new Uint8Array(startKey) : null;
        const endBytes = endKey ? new Uint8Array(endKey) : null;

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readwrite');
            const store = transaction.objectStore(storeName);
            const keysToDelete = [];
            const request = store.openCursor();

            request.onsuccess = (event) => {
                const cursor = event.target.result;
                if (cursor) {
                    const keyBytes = keyToBytes(cursor.key);
                    
                    // Check if key is in range
                    const afterStart = !startBytes || compareBytes(keyBytes, startBytes) >= 0;
                    const beforeEnd = !endBytes || compareBytes(keyBytes, endBytes) < 0;
                    
                    if (afterStart && beforeEnd) {
                        keysToDelete.push(cursor.key);
                    }
                    
                    cursor.continue();
                } else {
                    // Delete all collected keys
                    for (const key of keysToDelete) {
                        store.delete(key);
                    }
                }
            };

            transaction.oncomplete = () => {
                resolve(keysToDelete.length);
            };

            transaction.onerror = () => {
                reject(new Error(`Delete range failed: ${transaction.error?.message}`));
            };
        });
    }

    /**
     * Scans key-value pairs in a range.
     */
    async function scan(databaseName, storeName, startKey, endKey) {
        const db = await openDatabase(databaseName, storeName);
        const startBytes = startKey ? new Uint8Array(startKey) : null;
        const endBytes = endKey ? new Uint8Array(endKey) : null;

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readonly');
            const store = transaction.objectStore(storeName);
            const results = [];
            const request = store.openCursor();

            request.onsuccess = (event) => {
                const cursor = event.target.result;
                if (cursor) {
                    const keyBytes = keyToBytes(cursor.key);
                    
                    // Check if key is in range
                    const afterStart = !startBytes || compareBytes(keyBytes, startBytes) >= 0;
                    const beforeEnd = !endBytes || compareBytes(keyBytes, endBytes) < 0;
                    
                    if (afterStart && beforeEnd) {
                        const value = cursor.value instanceof Uint8Array 
                            ? cursor.value 
                            : new Uint8Array(cursor.value || []);
                        results.push({ 
                            key: keyBytes, 
                            value: value 
                        });
                    }
                    
                    cursor.continue();
                }
            };

            transaction.oncomplete = () => {
                // Sort results by key
                results.sort((a, b) => compareBytes(a.key, b.key));
                resolve(results);
            };

            transaction.onerror = () => {
                reject(new Error(`Scan failed: ${transaction.error?.message}`));
            };
        });
    }

    /**
     * Checks if any keys exist in a range.
     */
    async function hasAny(databaseName, storeName, startKey, endKey) {
        const db = await openDatabase(databaseName, storeName);
        const startBytes = startKey ? new Uint8Array(startKey) : null;
        const endBytes = endKey ? new Uint8Array(endKey) : null;

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readonly');
            const store = transaction.objectStore(storeName);
            const request = store.openCursor();
            let found = false;

            request.onsuccess = (event) => {
                const cursor = event.target.result;
                if (cursor && !found) {
                    const keyBytes = keyToBytes(cursor.key);
                    
                    const afterStart = !startBytes || compareBytes(keyBytes, startBytes) >= 0;
                    const beforeEnd = !endBytes || compareBytes(keyBytes, endBytes) < 0;
                    
                    if (afterStart && beforeEnd) {
                        found = true;
                        resolve(true);
                        return;
                    }
                    
                    cursor.continue();
                } else if (!found) {
                    resolve(false);
                }
            };

            transaction.onerror = () => {
                reject(new Error(`HasAny failed: ${transaction.error?.message}`));
            };
        });
    }

    /**
     * Gets the count of entries in the store.
     */
    async function count(databaseName, storeName) {
        const db = await openDatabase(databaseName, storeName);

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readonly');
            const store = transaction.objectStore(storeName);
            const request = store.count();

            request.onerror = () => {
                reject(new Error(`Count failed: ${request.error?.message}`));
            };

            request.onsuccess = () => {
                resolve(request.result);
            };
        });
    }

    /**
     * Clears all entries from the store.
     */
    async function clear(databaseName, storeName) {
        const db = await openDatabase(databaseName, storeName);

        return new Promise((resolve, reject) => {
            const transaction = db.transaction(storeName, 'readwrite');
            const store = transaction.objectStore(storeName);
            const request = store.clear();

            request.onerror = () => {
                reject(new Error(`Clear failed: ${request.error?.message}`));
            };

            transaction.oncomplete = () => {
                resolve();
            };
        });
    }

    // Expose functions to global scope for Blazor interop
    window.witDbIndex = {
        open: openDatabase,
        close: closeDatabase,
        get: get,
        put: put,
        delete: deleteKey,
        deleteRange: deleteRange,
        scan: scan,
        hasAny: hasAny,
        count: count,
        clear: clear
    };

})();
