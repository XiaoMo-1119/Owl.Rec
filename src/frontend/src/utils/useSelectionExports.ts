import { useCallback, useEffect, useRef, useState } from 'react';
import { api, bridge } from '../api/bridge';
import type { VideoRange } from './matchTimeline';
import type { SelectionNames } from './eventLabels';

interface ExportJob {
  id: string;
  label: string;
  percent?: number;
}

// Own the queue above ClipDetailPage so navigation never cancels a pending job.
export function useSelectionExports() {
  const [jobs, setJobs] = useState<ExportJob[]>([]);
  const tail = useRef(Promise.resolve());
  useEffect(() => bridge.on<{ jobId?: string; percent: number }>('export:progress', (event) => {
    if (event.jobId) setJobs((list) => list.map((job) =>
      job.id === event.jobId ? { ...job, percent: Math.min(99, Math.round(event.percent)) } : job));
  }), []);

  const enqueue = useCallback((label: string, clipId: string, ranges: VideoRange[], copy: boolean, limit?: number, names?: SelectionNames) => {
    const id = crypto.randomUUID();
    setJobs((list) => [...list, { id, label }]);
    const task = tail.current.then(async () => {
      setJobs((list) => list.map((job) => job.id === id ? { ...job, percent: 0 } : job));
      try {
        return await api.exportSelection(id, clipId, ranges, copy, limit, names);
      } finally {
        setJobs((list) => list.filter((job) => job.id !== id));
      }
    });
    tail.current = task.then(() => {}, () => {});
    return task;
  }, []);
  return { jobs, enqueue };
}
