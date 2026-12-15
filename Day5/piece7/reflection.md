# Week 1 Reflection — Kavin V

> Transcription of the original handwritten reflection (two pages, scanned), with four paragraphs added later to answer the assessment questions. Each added paragraph is wrapped in `<!-- ADDED Qn -->` markers; everything else is the original text, unchanged. Spelling and grammar are left as written except where a handwritten word was clearly a slip. `[unclear]` marks text that could not be read. The scan clips the right edge of some lines on both pages, so a few line breaks are reconstructed; they are marked `[cut off in scan]`. The original PDF is not committed because it carries personal identifiers.
>
> Header on page 1: Name: Kavin V · Date: 11/12/26

<!-- BEGIN-BODY -->
I would like to share my reflection on the first week of the thinkbridge training program, which has been a valuable learning experience for me, both technically and professionally.

Although I am a fresher in software development with previous experience working in IT support, this was my first experience working in a professional software development environment. C# & .NET was also completely new to me, but with AI assistance, I was able to quickly understand its basic syntax, programming concepts & backend development practices.

AI played a major role throughout my assessments, particularly in code generation, refactoring, debugging and test creation. However I focused on guiding AI effectively to make the application efficient, maintainable, reliable and secure. Refactoring the god-method controllers helped me understand clean architecture, separation of concerns and the importance of assigning clear responsibilities to different components.

<!-- ADDED Q1 -->
AI accelerated the Day 5 N+1 query optimization exercise the most. It helped me identify repeated database calls, refactor the query and create performance tests, and the database calls dropped from 51 to 1. This showed me that measuring performance matters more than assuming code is efficient.
<!-- /ADDED Q1 -->

One of my major achievement this week was developing the Quote API application using .NET [cut off in scan]. I started with a minimal API and gradually developed into a structured backend application with database integration, authentication, authorization, validation, exception handling, structured logging and automated testing. This helped me understand how a simple application can evolve into a production oriented backend system.

Through this week, I learned several new concepts, including dependency inj[ection] [cut off in scan], singleton, scoped and transient lifetimes, idempotency, domain driven design, asynchronous programming, cancellation tokens, JWT authentication, OAUTH 2.0, OpenID Connect, Microsoft Entra ID, and refresh token rotation.

From my perspective, handling AI responsibly is equally important as using it effectively. I configured Claude & Github Copilot with restrictions that required my approval before modifying files. Since AI is not always accurate, I believe reviewing its suggestions, verifying implementations, and understanding the changes are essential responsibilities of developer. I also learned that successful compilation alone does not guarantee correct business logic or security.

<!-- ADDED Q2 -->
AI did get something subtly wrong in the Polly resilience exercise. It wrote a test that assumed retry delays would always increase, but exponential backoff with jitter does not guarantee strictly increasing delays. My targeted mutation checks exposed that assertion as flaky by design, and we replaced it with a test that compares the mean delays over 100 independent runs (442, 571 and 1,039 ms), which grow on average.
<!-- /ADDED Q2 -->

Another significant achievement was deploying the Quote API backend application to Azure Container Apps. The entire cloud deployment process was completely new to me, and it provided valuable practical experience in understanding how backend applications are deployed and operated in a cloud environment.

<!-- ADDED Q3 -->
My weakest competency is understanding C# and .NET internals without relying on AI. Before Week 2 I plan to practise writing small programs, debugging manually, reading existing code and explaining each implementation before accepting AI-generated changes.
<!-- /ADDED Q3 -->

<!-- ADDED Q4 -->
What surprised me about the pace was that within one week I went from learning basic C# to deploying an authenticated API on Azure. AI accelerated development, but reviewing, testing and understanding the implementation still required significant human effort.
<!-- /ADDED Q4 -->

Overall this week taught me that AI can accelerate software development significantly, but it cannot replace a developer's understanding, decision making and ownership.

Thank you for providing this valuable learning opportunity.
<!-- END-BODY -->
