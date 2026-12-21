/* Copyright (C) 2026 Tal Aloni <tal.aloni.il@gmail.com>. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 */
using System.Collections.Generic;
using SMBLibrary.SMB2;

namespace SMBLibrary.Server
{
    /// <summary>
    /// SMB2 request chains of a single tree connect, waiting to be processed in the order they were received.
    /// </summary>
    internal class TreeRequestQueue
    {
        public Queue<List<SMB2Command>> Requests = new Queue<List<SMB2Command>>();
        public bool IsProcessing;
    }
}
