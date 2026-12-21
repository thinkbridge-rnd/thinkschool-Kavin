import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { QuotesExplorer } from './app/quotes/quotes-explorer';

bootstrapApplication(QuotesExplorer, appConfig).catch((err) => console.error(err));
