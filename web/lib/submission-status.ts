export const submissionStatuses=['new','reviewing','accepted','rejected'] as const;
export type SubmissionStatus=typeof submissionStatuses[number];
export const submissionStatusLabels:Record<SubmissionStatus,string>={new:'Nueva',reviewing:'En revisión',accepted:'Aceptada',rejected:'Rechazada'};
export function isSubmissionStatus(value:unknown):value is SubmissionStatus {return submissionStatuses.includes(value as SubmissionStatus);}
