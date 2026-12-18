-- Day 9 Piece 2 - CAPTURE THE DEADLOCK GRAPH from the built-in system_health Extended Events session.
-- Run in any window AFTER a deadlock happened. Read-only. system_health is always running, so nothing to enable.
-- QUOTED_IDENTIFIER must be ON for the XML methods (.value/.query); when it was OFF in my first attempt
-- the query failed (see README).
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

-- 1. Summary of the most recent deadlocks: time, victim, and the two processes
;WITH deadlocks AS (
    SELECT CAST(event_data AS xml) AS ed
    FROM sys.fn_xe_file_target_read_file(N'system_health*.xel', NULL, NULL, NULL)
    WHERE object_name = N'xml_deadlock_report'
)
SELECT TOP (5)
    ed.value('(event/@timestamp)[1]', 'datetime2')                                                    AS event_utc,
    ed.value('(event/data[@name="xml_report"]/value/deadlock/victim-list/victimProcess/@id)[1]', 'nvarchar(100)') AS victim_process_id,
    ed.value('(event/data[@name="xml_report"]/value/deadlock/process-list/process[1]/@spid)[1]', 'int') AS process1_spid,
    ed.value('(event/data[@name="xml_report"]/value/deadlock/process-list/process[2]/@spid)[1]', 'int') AS process2_spid,
    ed.value('(event/data[@name="xml_report"]/value/deadlock/resource-list/keylock[1]/@objectname)[1]', 'nvarchar(200)') AS resource_table
FROM deadlocks
ORDER BY event_utc DESC;
GO

-- 2. The full deadlock graph XML of the latest deadlock.
-- In SSMS click the XML cell, then File > Save As to get a .xml file (save it as .xdl to open the diagram).
-- With sqlcmd output is truncated by default; use the -y/-Y settings or save from SSMS/Azure Data Studio instead.
;WITH deadlocks AS (
    SELECT CAST(event_data AS xml) AS ed
    FROM sys.fn_xe_file_target_read_file(N'system_health*.xel', NULL, NULL, NULL)
    WHERE object_name = N'xml_deadlock_report'
)
SELECT TOP (1)
    ed.value('(event/@timestamp)[1]', 'datetime2')                         AS event_utc,
    ed.query('(event/data[@name="xml_report"]/value/deadlock)[1]')         AS deadlock_graph
FROM deadlocks
ORDER BY event_utc DESC;
GO
