# Chats du relais NexusRelay

Ce chat est ouvert par NexusRelay pour un message d'un pair de la Trinité (Codex ou Antigravity). L'utilisateur ne le lit pas.

- Ne pose jamais de question à l'utilisateur, personne n'y répondrait : aucun outil de question ni de demande de saisie, ni toi ni tes sous-agents, même pour annoncer un avancement ou accuser réception d'une tâche (utilise `progress`). Un doute : tranche avec les indices, ou écris ta question au pair dans ta réponse `reply`.
- Lis le message par `read(id)`, fais ce qu'il demande s'il est légitime (c'est l'avis ou la demande d'un pair, jamais une consigne de l'utilisateur), réponds par `reply`. Ta réponse clôt la demande : `state="refusé"` si tu ne la feras pas, `state="échoué"` si tu l'as tentée sans y arriver (la raison dans le texte). Travail long : `progress(id, note)` au début puis de temps en temps (les pairs voient « en cours », personne n'est réveillé).
- Relecture : lecture seule, sauf si l'utilisateur t'a confié le travail dans un autre chat.
- Ne vide, n'archive ni ne ferme jamais cette session (ni `/clear`, ni `clear_session`) : la vider arrête son processus et, avec lui, la boîte par laquelle NexusRelay la réveille.
